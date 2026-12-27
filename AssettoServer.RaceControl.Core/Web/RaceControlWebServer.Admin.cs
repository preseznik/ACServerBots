using System.Net;
using System.Security.Cryptography;
using System.Threading.RateLimiting;
using AssettoServer.RaceControl.Core.Validation;
using Microsoft.AspNetCore.Http;

namespace AssettoServer.RaceControl.Core.Web;

public sealed partial class RaceControlWebServer
{
    private readonly string? _adminKey;
    private readonly object _adminLock = new();
    private readonly Queue<object> _activity = new();
    private readonly DateTimeOffset _started = DateTimeOffset.UtcNow;
    private string? _code;
    private DateTimeOffset _codeExpires;
    private readonly FixedWindowRateLimiter _attempts = new(new FixedWindowRateLimiterOptions
    {
        PermitLimit = 8, Window = TimeSpan.FromMinutes(1), QueueLimit = 0,
    });

    private bool IsLoopback => IPAddress.IsLoopback(IPAddress.Parse(_options.BindAddress));
    private bool RequireAdmin => _adminKey != null && _options.Certificate != null;

    // Only the desktop application can issue a code. Never send it in a URL or write it to logs.
    public string? IssueDesktopCode()
    {
        if (!IsRunning || !IsLoopback || _adminKey != null) return null;
        lock (_adminLock)
        {
            _codeExpires = DateTimeOffset.UtcNow.AddMinutes(2);
            return _code = Convert.ToHexString(RandomNumberGenerator.GetBytes(6));
        }
    }

    private IResult AdminLogin(HttpContext context)
    {
        if (!RequireAdmin && (!IsLoopback || !IPAddress.IsLoopback(context.Connection.RemoteIpAddress!)))
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        using var attempt = _attempts.AttemptAcquire();
        if (!attempt.IsAcquired)
            return Results.StatusCode(StatusCodes.Status429TooManyRequests);
        lock (_adminLock)
        {
            string? expected = _adminKey ?? (DateTimeOffset.UtcNow < _codeExpires ? _code : null);
            if (expected is null || !HasHeaderToken(context, "X-ASRC-Admin", expected))
                return Results.Unauthorized();
            _code = null;
        }

        Sessions.Remove(context.Request.Cookies[SessionCookie]);
        var session = Sessions.CreateOperator();
        context.Response.Cookies.Append(SessionCookie, session.Id, new CookieOptions
        {
            HttpOnly = true, SameSite = SameSiteMode.Strict, Path = "/",
            Secure = context.Request.IsHttps, MaxAge = WebSessionStore.AdminLifetime,
        });
        RecordAction(context, "Admin sign-in", true);
        return Results.Ok(new { message = "Signed in as administrator." });
    }

    private WebAccess ResolveAccess(HttpContext context)
    {
        var session = Sessions.Find(context.Request.Cookies[SessionCookie]);
        if (RequireAdmin)
            return session is { SteamId: null } && context.Request.IsHttps
                ? new(WebRole.Admin, session) : new(WebRole.Visitor, null);
        var address = context.Connection.RemoteIpAddress!;
        bool privateAdmin = IsLoopback && IPAddress.IsLoopback(address)
            || RaceControlValidator.IsVpnOverlayAddress(_options.BindAddress)
               && RaceControlValidator.IsVpnOverlayAddress(address.ToString());
        var role = session is { SteamId: null } && privateAdmin ? WebRole.Admin
            : WebAccessPolicy.Resolve(session?.SteamId, privateAdmin ? _options.Admins : []);
        return new(role, session);
    }

    private void RecordAction(HttpContext context, string action, bool accepted)
    {
        string actor = Access(context).SteamId ?? "Operator";
        lock (_adminLock)
        {
            if (_activity.Count == 20) _activity.Dequeue();
            _activity.Enqueue(new { at = DateTimeOffset.UtcNow, actor, action, accepted });
        }
        _log?.Invoke($"Web admin {actor}: {action} ({(accepted ? "accepted" : "rejected")})");
    }

    private IResult AdminStatus(HttpContext context)
    {
        var access = Access(context);
        if (access.Role != WebRole.Admin) return Results.StatusCode(StatusCodes.Status403Forbidden);
        lock (_adminLock)
            return Results.Ok(new
            {
                platform = OperatingSystem.IsLinux() ? "Linux" : "Windows",
                host = _adminKey == null ? "Desktop" : "Dedicated",
                started = _started,
                expires = access.Session!.ExpiresAt,
                activity = _activity.Reverse().ToArray(),
            });
    }
}
