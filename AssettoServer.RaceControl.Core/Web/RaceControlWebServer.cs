using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using AssettoServer.RaceControl.Core.Infrastructure;
using AssettoServer.RaceControl.Core.History;
using AssettoServer.RaceControl.Core.Players;
using AssettoServer.RaceControl.Core.Runtime;
using AssettoServer.RaceControl.Core.Validation;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace AssettoServer.RaceControl.Core.Web;

public sealed partial class RaceControlWebServer : IAsyncDisposable
{
    public const int ApiVersion = 1;
    private const string ControlHeader = "X-ASRC-Control";
    private const string SessionHeader = "X-ASRC-Session";
    internal string SessionCookie => (_options.Certificate == null && !PlayersOnly ? "" : "__Host-") + $"asrc_session_{_options.Port}";
    private const string SignInCookie = "asrc_signin";
    private const string AccessKey = "asrc.access";
    private const string CallbackPath = "/auth/steam/callback";

    private readonly RaceControlWebServerOptions _options;
    private readonly RaceControlPaths _paths;
    private readonly HistorySnapshots _snapshots;
    private readonly IRaceControlWebControl _control;
    private readonly PlayerRegistrationStore? _registrations;
    private readonly SteamOpenId _steam;
    private readonly HttpClient? _ownedSteamHttp;
    private readonly Action<string>? _log;
    private readonly SemaphoreSlim _actionLock = new(1, 1);
    private readonly CancellationTokenSource _shutdown = new();
    private WebApplication? _application;

    public RaceControlWebServer(RaceControlWebServerOptions options, RaceControlPaths paths,
        IRaceControlWebControl control, Action<string>? log = null,
        PlayerRegistrationStore? registrations = null, HttpClient? steamHttp = null, WebSessionStore? sessions = null,
        string? adminKey = null)
    {
        if (adminKey != null && (adminKey.Length != 64 || !adminKey.All(Uri.IsHexDigit)))
            throw new ArgumentException("Expected a 32-byte administrator key in hex.", nameof(adminKey));
        if (options.PlayerOrigin != null && (adminKey != null || sessions != null || options.Admins.Count != 0))
            throw new ArgumentException("Player listeners require independent sessions and no administrator credentials.");
        _adminKey = adminKey;
        _snapshots = new(paths.LeaderboardsFile);
        _options = options;
        if (adminKey != null && options.Enabled)
        {
            if (!options.TryValidate(out var error)) throw new InvalidOperationException(error);
            if (!IsLoopback && options.Certificate == null)
                throw new InvalidOperationException("Set ASRC_WEB_CERTIFICATE to a private HTTPS certificate file for LAN access.");
        }
        _paths = paths;
        _control = control;
        _log = log;
        _registrations = registrations;
        if (steamHttp is null)
        {
            _ownedSteamHttp = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
            steamHttp = _ownedSteamHttp;
        }
        _steam = new SteamOpenId(steamHttp);
        Sessions = sessions ?? new WebSessionStore();
    }

    public bool IsRunning => _application is not null;
    public string BrowserUrl => _options.BrowserUrl;
    internal WebSessionStore Sessions { get; }

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        if (_application is not null)
            return;
        if (!_options.Enabled)
            return;
        if (!_options.TryValidate(out string error))
            throw new InvalidOperationException(error);

        var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
        {
            ApplicationName = typeof(RaceControlWebServer).Assembly.GetName().Name,
        });
        builder.Logging.ClearProviders();
        if (!PlayersOnly) builder.Services.AddHostedService(_ => _snapshots);
        builder.WebHost.UseKestrel(kestrel =>
        {
            if (PlayersOnly)
            {
                _playerRequests = new(new() { PermitLimit = 240, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 });
                kestrel.Limits.MaxRequestBodySize = 16384;
                kestrel.Limits.MaxConcurrentConnections = 512;
            }
            kestrel.Listen(IPAddress.Parse(_options.BindAddress), _options.Port, endpoint =>
            {
                if (_options.Certificate != null) endpoint.UseHttps(_options.Certificate);
            });
        });

        var app = builder.Build();
        if (_adminKey != null)
        {
            app.UsePathBase("/admin");
            app.UseRouting();
        }
        app.Use(async (context, next) =>
        {
            if (PlayersOnly)
            {
                if (!PlayerRoute(context.Request) || context.Request.Path == "/signin.js")
                {
                    context.Response.StatusCode = StatusCodes.Status404NotFound;
                    return;
                }
                // HTTP exists only on the loopback hop from a local HTTPS proxy.
                // Never derive the public origin or privileges from forwarding headers.
                if (_options.Certificate == null)
                {
                    if (context.Connection.RemoteIpAddress is not { } address || !IPAddress.IsLoopback(address))
                    {
                        context.Response.StatusCode = StatusCodes.Status403Forbidden;
                        return;
                    }
                    context.Request.Scheme = "https";
                }
            }
            if (!TryGetOrigin(context, out var origin))
            {
                context.Response.StatusCode = StatusCodes.Status400BadRequest;
                return;
            }
            // A private bind alone still accepts requests forwarded by the router.
            if (context.Connection.RemoteIpAddress is not { } remote
                || (IsLoopback && !IPAddress.IsLoopback(remote))
                || (!PlayersOnly && (!RaceControlValidator.TryHostAddress(remote.ToString(), out _, out _)
                    || context.Request.Headers.Keys.Any(h => h.Equals("Forwarded", StringComparison.OrdinalIgnoreCase)
                        || h.StartsWith("X-Forwarded-", StringComparison.OrdinalIgnoreCase))))
                || (!HttpMethods.IsGet(context.Request.Method) && context.Request.Headers.TryGetValue("Origin", out var from)
                    && !string.Equals(from, origin, StringComparison.OrdinalIgnoreCase)))
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
            if (PlayersOnly && !AllowPlayerRequest(context.Request))
            {
                context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
                return;
            }
            using var requestLifetime = CancellationTokenSource.CreateLinkedTokenSource(
                context.RequestAborted, _shutdown.Token);
            context.RequestAborted = requestLifetime.Token;
            context.Response.Headers["X-Content-Type-Options"] = "nosniff";
            context.Response.Headers["Referrer-Policy"] = "no-referrer";
            context.Response.Headers["X-Frame-Options"] = "DENY";
            context.Response.Headers["Content-Security-Policy"] =
                "default-src 'self'; script-src 'self'; style-src 'self'; "
                + "connect-src 'self'; img-src 'self' data:; frame-ancestors 'none'";
            context.Response.Headers.CacheControl = "no-store";
            var access = ResolveAccess(context);
            context.Items[AccessKey] = access;
            if (_adminKey != null && !AdminPage(context) && !PlayerRoute(context.Request))
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                return;
            }
            if (AdminPage(context) && access.Role != WebRole.Admin)
            {
                var path = context.Request.Path.Value;
                if (HttpMethods.IsGet(context.Request.Method) && path is "" or "/" or null)
                {
                    await WriteAssetAsync(context, "signin.html", "text/html; charset=utf-8");
                    return;
                }
                if (!(HttpMethods.IsPost(context.Request.Method) && path == "/auth/admin"))
                {
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    return;
                }
            }
            await next();
        });

        app.MapGet("/", context => WriteAssetAsync(context, "index.html", "text/html; charset=utf-8"));
        app.MapGet("/styles.css", context => WriteAssetAsync(context, "styles.css", "text/css; charset=utf-8"));
        app.MapGet("/app.js", context => WriteAssetAsync(context, "app.js", "text/javascript; charset=utf-8"));
        app.MapGet("/boards.js", context => WriteAssetAsync(context, "boards.js", "text/javascript; charset=utf-8"));
        app.MapGet("/api/v1/boards", Leaderboards);
        if (!PlayersOnly)
        {
            app.MapGet("/api/v1/history/{action}", HistoryAdmin);
            app.MapPost("/api/v1/history", ChangeHistoryAsync);
            app.MapGet("/signin.js", context => WriteAssetAsync(context, "signin.js", "text/javascript; charset=utf-8"));
            app.MapGet("/api/v1/health", () => Results.Ok(new
            {
                status = "ok",
                apiVersion = ApiVersion,
                localOwnerOnly = false,
                steamSignIn = true,
            }));
            app.MapPost("/auth/admin", AdminLogin);
            app.MapGet("/api/v1/admin", AdminStatus);
            MapEditor(app);
            app.MapPost("/api/v1/actions/{action}", ExecuteActionAsync);
            app.MapPost("/api/v1/environment", SetEnvironmentAsync);
        }
        app.MapGet("/api/v1/status", GetStatus);
        app.MapGet("/api/v1/track", GetTrack);

        app.MapGet("/auth/steam/login", BeginSteamSignIn);
        app.MapGet(CallbackPath, CompleteSteamSignInAsync);
        app.MapPost("/auth/logout", SignOut);
        app.MapGet("/api/v1/me", GetMe);
        app.MapGet("/api/v1/overview", GetOverview);
        app.MapGet("/api/v1/media", GetMediaAsync);
        app.MapGet("/api/v1/event", GetEvent);
        app.MapPost("/api/v1/registration", RegisterAsync);
        app.MapDelete("/api/v1/registration", Withdraw);

        try { await app.StartAsync(cancellationToken); }
        catch
        {
            await app.DisposeAsync();
            throw;
        }
        _application = app;
        _log?.Invoke($"Web GUI listening at {BrowserUrl}");
        if (_adminKey != null)
        {
            _log?.Invoke($"Admin dashboard at {BrowserUrl}admin");
            await _actionLock.WaitAsync(cancellationToken);
            try { await RestorePlayersAsync(); }
            finally { _actionLock.Release(); }
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        var app = Interlocked.Exchange(ref _application, null);
        if (app is null)
            return;
        _shutdown.Cancel();
        await app.StopAsync(cancellationToken);
        await StopPlayersAsync();
        await app.DisposeAsync();
        _log?.Invoke("Web GUI stopped.");
    }

    private static WebAccess Access(HttpContext context) => (WebAccess)context.Items[AccessKey]!;

    private IResult GetStatus(HttpContext context)
    {
        context.Response.Headers.CacheControl = "no-store";
        var access = Access(context);
        var launcher = _control.GetState();
        var live = launcher.CanStopServer || launcher.CanStartSession
            ? new LiveRaceControlClient(_paths.WorkingInstanceDirectory).TryReadSnapshot() : null;
        if (PlayersOnly)
            launcher = launcher with { JoinAddress = "", JoinLink = "", JoinSummary = "" };
        if (Dedicated && launcher.CanStopServer && _control is IWebEventHost editor
            && editor.ReadEvent()?.RunningHosting is { Internet: true } running)
        {
            var invite = running.Invite(live?.ServerRunning == true ? live.Network?.PublicAddress : null);
            launcher = launcher with { JoinAddress = invite?.Endpoint ?? "", JoinLink = invite?.ContentManagerLink ?? "",
                JoinSummary = invite?.Summary ?? "Waiting for a public IPv4 address." };
        }
        if (Dedicated && access.Role != WebRole.Admin)
        {
            // A spectator only needs race telemetry, not host diagnostics or command results.
            if (live != null) { live.Network = null; live.LastCommand = null; }
            launcher = launcher with { CanLaunchServer = false, CanStopServer = false, CanRestartServer = false,
                CanStartSession = false, CanStopSession = false, CanRestartSession = false };
        }
        return Results.Ok(new
        {
            schemaVersion = ApiVersion,
            generatedAt = DateTimeOffset.UtcNow,
            localOwnerOnly = false,
            role = access.Role.ToString().ToLowerInvariant(),
            webAddress = BrowserUrl,
            // Only admins can operate the server and race; others watch.
            controlToken = access.Role == WebRole.Admin ? access.Session!.CsrfToken : null,
            networkAdmin = PrivateControl && access.Role == WebRole.Admin && _control is IWebEventHost,
            bindingStatus = access.Role == WebRole.Admin && _adminKey != null && _control is IWebEventHost host
                ? host.ReadEvent()?.BindingStatus : null,
            launcher,
            live,
        });
    }

    private IResult GetTrack(HttpContext context)
    {
        context.Response.Headers.CacheControl = "no-store";
        var track = new LiveRaceControlClient(_paths.WorkingInstanceDirectory).TryReadTrack();
        return track is null ? Results.NoContent() : Results.Ok(track);
    }

    private async Task<IResult> ExecuteActionAsync(string action, HttpContext context,
        CancellationToken cancellationToken)
    {
        if (!IsAdminRequest(context))
            return Results.StatusCode(StatusCodes.Status403Forbidden);

        if (!TryParseAction(action, out var parsed))
            return Results.NotFound(new { message = "Unknown Race Control action." });
        if (!await _actionLock.WaitAsync(0, cancellationToken))
            return Results.Conflict(new { message = "Another web action is already running." });

        try
        {
            if (parsed is (RaceControlWebAction.LaunchServer or RaceControlWebAction.RestartServer)
                && _control is IWebEventHost editor && editor.ReadEvent() is { } host
                && (host.Preset.Network.IsInternet || host.RunningHosting?.Internet == true))
            {
                if (!PrivateControl || context.Request.Headers["X-ASRC-Hosting"].ToString() != NetworkRevision(host))
                    return Results.Conflict(new { message = "Review and confirm Internet hosting for this event." });
            }
            RaceControlWebActionResult result = await _control.ExecuteAsync(parsed, cancellationToken);
            RecordAction(context, action, result.Accepted);
            return result.Accepted ? Results.Ok(result) : Results.Conflict(result);
        }
        finally
        {
            _actionLock.Release();
        }
    }

    private async Task<IResult> SetEnvironmentAsync(HttpContext context,
        CancellationToken cancellationToken)
    {
        if (!IsAdminRequest(context))
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (!await _actionLock.WaitAsync(0, cancellationToken))
            return Results.Conflict(new { message = "Another web action is already running." });

        try
        {
            var request = await context.Request.ReadFromJsonAsync<RaceControlWebEnvironmentRequest>(
                cancellationToken: cancellationToken);
            if (request is null)
                return Results.BadRequest(new { message = "Environment request is missing." });
            RaceControlWebActionResult result = await _control.SetEnvironmentAsync(request,
                cancellationToken);
            RecordAction(context, "Environment", result.Accepted);
            return result.Accepted ? Results.Ok(result) : Results.Conflict(result);
        }
        finally
        {
            _actionLock.Release();
        }
    }

    /// <summary>Admin role plus the page's control token, so another site can't trigger actions.</summary>
    private bool IsAdminRequest(HttpContext context) =>
        Access(context).Role == WebRole.Admin && HasHeaderToken(context, ControlHeader, Access(context).Session!.CsrfToken);

    private static bool HasHeaderToken(HttpContext context, string header, string expected) =>
        context.Request.Headers.TryGetValue(header, out var supplied)
        && CryptographicOperations.FixedTimeEquals(
            System.Text.Encoding.UTF8.GetBytes(supplied.ToString()),
            System.Text.Encoding.UTF8.GetBytes(expected));

    // ---- Steam sign-in -------------------------------------------------------------------------

    private IResult BeginSteamSignIn(HttpContext context)
    {
        if (!TryGetOrigin(context, out string origin))
            return Results.BadRequest(new { message = $"Open the Web GUI at {BrowserUrl} to sign in." });
        string state = Sessions.BeginSignIn();
        context.Response.Cookies.Append(SignInCookie, state, new CookieOptions
        {
            HttpOnly = true,
            Secure = context.Request.IsHttps,
            SameSite = SameSiteMode.Lax,
            Path = "/auth/steam",
            MaxAge = WebSessionStore.SignInLifetime,
            IsEssential = true,
        });
        string returnTo = $"{origin}{CallbackPath}?state={Uri.EscapeDataString(state)}";
        return Results.Redirect(SteamOpenId.BuildLoginUrl(returnTo, origin + "/"));
    }

    private async Task<IResult> CompleteSteamSignInAsync(HttpContext context, CancellationToken cancellationToken)
    {
        context.Response.Cookies.Delete(SignInCookie, new CookieOptions { Path = "/auth/steam", Secure = context.Request.IsHttps });
        if (!TryGetOrigin(context, out string origin))
            return Results.BadRequest();

        string? state = context.Request.Query["state"];
        if (state is null || state != context.Request.Cookies[SignInCookie] || !Sessions.CompleteSignIn(state)
            || context.Request.Query["openid.return_to"] != $"{origin}{CallbackPath}?state={Uri.EscapeDataString(state)}")
            return Results.Redirect("/?signin=expired#players");

        var parameters = context.Request.Query.ToDictionary(pair => pair.Key, pair => pair.Value.ToString());
        string? steamId = await _steam.VerifyAsync(parameters, origin + CallbackPath, cancellationToken);
        if (steamId is null || !Sessions.TryUseNonce(parameters.GetValueOrDefault("openid.response_nonce")))
        {
            _log?.Invoke("Steam sign-in was rejected.");
            return Results.Redirect("/?signin=failed#players");
        }

        Sessions.Remove(context.Request.Cookies[PlayerCookie]);
        var session = Sessions.Create(steamId, Dedicated ? LocalSteamAdmin(steamId) : _options.Admins.Contains(steamId));
        context.Response.Cookies.Append(PlayerCookie, session.Id, new CookieOptions
        {
            HttpOnly = true,
            Secure = context.Request.IsHttps,
            SameSite = SameSiteMode.Lax,
            Path = "/",
            MaxAge = session.ExpiresAt - DateTimeOffset.UtcNow,
            IsEssential = true,
        });
        _log?.Invoke($"Steam sign-in: {steamId}");
        return Results.Redirect("/#players");
    }

    private IResult SignOut(HttpContext context)
    {
        var access = Access(context);
        if (access.Session is null || !HasHeaderToken(context, SessionHeader, access.Session.CsrfToken))
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        if (access.Role == WebRole.Admin) RecordAction(context, "Sign out", true);
        Sessions.Remove(access.Session.Id);
        context.Response.Cookies.Delete(access.SteamId == null ? SessionCookie : PlayerCookie,
            new CookieOptions { Path = "/", Secure = context.Request.IsHttps });
        return Results.Ok(new { message = "Signed out." });
    }

    /// <summary>
    /// The address the browser used, accepted only when it is this listener's own address (or localhost
    /// for a loopback listener), so Steam always returns players here.
    /// </summary>
    private bool TryGetOrigin(HttpContext context, out string origin)
    {
        var host = context.Request.Host;
        if (_options.PlayerOrigin is { } website)
        {
            origin = website.GetLeftPart(UriPartial.Authority);
            return context.Request.IsHttps && (string.Equals(host.Value, website.Authority, StringComparison.OrdinalIgnoreCase)
                || website.IsDefaultPort && string.Equals(host.Value, website.Host + ":443", StringComparison.OrdinalIgnoreCase));
        }
        bool loopbackListener = IPAddress.TryParse(_options.BindAddress, out var bind) && IPAddress.IsLoopback(bind);
        bool knownHost = string.Equals(host.Host, _options.BindAddress, StringComparison.OrdinalIgnoreCase)
                         || (loopbackListener && string.Equals(host.Host, "localhost", StringComparison.OrdinalIgnoreCase));
        int defaultPort = context.Request.IsHttps ? 443 : 80;
        origin = $"{context.Request.Scheme}://{host.Host}" + (_options.Port == defaultPort ? "" : $":{_options.Port}");
        return knownHost && (host.Port ?? defaultPort) == _options.Port
            && context.Request.IsHttps == (_options.Certificate != null);
    }

    // ---- Overview ------------------------------------------------------------------------------

    private IResult GetOverview(HttpContext context)
    {
        context.Response.Headers.CacheControl = "no-store";
        var overview = _control.GetOverview();
        return overview is null ? Results.Ok(new { available = false }) : Results.Ok(new { available = true, overview });
    }

    private static readonly Dictionary<string, string> ImageTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
    };

    private async Task GetMediaAsync(HttpContext context)
    {
        string key = context.Request.Query["key"].ToString();
        string? path = key.Length is > 0 and <= 300 ? _control.GetMediaPath(key) : null;
        FileInfo? file = path is null ? null : new FileInfo(path);
        if (file is not { Exists: true, Length: > 0 and <= 15 * 1024 * 1024 }
            || !ImageTypes.TryGetValue(file.Extension, out var contentType))
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }
        context.Response.ContentType = contentType;
        context.Response.Headers.CacheControl = Dedicated ? "no-store" : "private, max-age=300";
        await using var stream = new FileStream(file.FullName, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        await stream.CopyToAsync(context.Response.Body, context.RequestAborted);
    }

    // ---- Players -------------------------------------------------------------------------------

    private IResult GetMe(HttpContext context)
    {
        context.Response.Headers.CacheControl = "no-store";
        var access = Access(context);
        return Results.Ok(new
        {
            role = access.Role.ToString().ToLowerInvariant(),
            signedIn = access.Session is not null,
            steamId = access.SteamId,
            sessionToken = access.Session?.CsrfToken,
            adminOnly = AdminPage(context),
            adminLogin = PlayersOnly ? null : _adminKey != null ? "key" : IsLoopback ? "code" : "steam",
        });
    }

    private IResult GetEvent(HttpContext context)
    {
        context.Response.Headers.CacheControl = "no-store";
        var access = Access(context);
        var info = _registrations is null ? null : _control.GetPlayerEvent();
        if (info is null)
            return Results.Ok(new { available = false });

        var registrations = _registrations!.List(info.PresetId);
        var carNames = info.Cars.ToDictionary(car => car.Id, car => car.Name, StringComparer.OrdinalIgnoreCase);
        bool isAdmin = access.Role == WebRole.Admin;
        return Results.Ok(new
        {
            available = true,
            info.EventName,
            info.Track,
            info.Layout,
            info.IsOpen,
            info.ScheduledStart,
            info.Note,
            info.IsTeamEvent,
            info.Cars,
            registeredCount = registrations.Count,
            roster = registrations.OrderBy(registration => registration.RegisteredAt).Select(registration => new
            {
                registration.DisplayName,
                registration.TeamName,
                preferredCar = carNames.GetValueOrDefault(registration.PreferredCarId, registration.PreferredCarId),
                // Steam IDs are only shown to admins, who assign them to cars.
                steamId = isAdmin ? registration.SteamId : null,
                isYou = registration.SteamId == access.SteamId,
            }),
            myRegistration = access.SteamId is { } steamId
                ? registrations.FirstOrDefault(registration => registration.SteamId == steamId)
                : null,
        });
    }

    private async Task<IResult> RegisterAsync(HttpContext context, CancellationToken cancellationToken)
    {
        if (!TryGetPlayer(context, out var session, out var problem))
            return problem!;
        var info = _control.GetPlayerEvent();
        if (info is not { IsOpen: true })
            return Results.Conflict(new { message = "Registration for this event is closed." });

        PlayerRegistrationRequest? request;
        try
        {
            request = await context.Request.ReadFromJsonAsync<PlayerRegistrationRequest>(cancellationToken);
        }
        catch (System.Text.Json.JsonException)
        {
            request = null;
        }
        if (request is null)
            return Results.BadRequest(new { message = "Registration details are missing." });

        var result = _registrations!.Register(info.PresetId, session!.SteamId!, request,
            info.Cars.Select(car => car.Id).ToArray(), DateTimeOffset.UtcNow);
        return result.Accepted ? Results.Ok(result) : Results.BadRequest(result);
    }

    private IResult Withdraw(HttpContext context)
    {
        if (!TryGetPlayer(context, out var session, out var problem))
            return problem!;
        var info = _control.GetPlayerEvent();
        if (info is null)
            return Results.Conflict(new { message = "There is no event to withdraw from." });
        bool removed = _registrations!.Remove(info.PresetId, session!.SteamId!);
        return Results.Ok(new { message = removed ? "Your registration was withdrawn." : "You weren't registered." });
    }

    /// <summary>A signed-in player (or admin) whose request carries their session token.</summary>
    private bool TryGetPlayer(HttpContext context, out WebSession? session, out IResult? problem)
    {
        session = Access(context).Session;
        problem = null;
        if (_registrations is null)
            problem = Results.NotFound(new { message = "Registration isn't available." });
        else if (session?.SteamId is null)
            problem = Results.Json(new { message = "Sign in through Steam first." }, statusCode: StatusCodes.Status401Unauthorized);
        else if (!HasHeaderToken(context, SessionHeader, session.CsrfToken))
            problem = Results.StatusCode(StatusCodes.Status403Forbidden);
        return problem is null;
    }

    private static bool TryParseAction(string value, out RaceControlWebAction action)
    {
        action = value.ToLowerInvariant() switch
        {
            "launch-server" => RaceControlWebAction.LaunchServer,
            "stop-server" => RaceControlWebAction.StopServer,
            "restart-server" => RaceControlWebAction.RestartServer,
            "start-session" => RaceControlWebAction.StartSession,
            "stop-session" => RaceControlWebAction.StopSession,
            "restart-session" => RaceControlWebAction.RestartSession,
            _ => (RaceControlWebAction)(-1),
        };
        return Enum.IsDefined(action);
    }

    private async Task WriteAssetAsync(HttpContext context, string filename, string contentType)
    {
        context.Response.ContentType = contentType;
        context.Response.Headers.CacheControl = Dedicated ? "no-store" : "no-cache";
        string resourceName = $"AssettoServer.RaceControl.Core.Assets.Web.{filename}";
        await using Stream? stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(resourceName);
        if (stream is null)
        {
            context.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }
        if (Dedicated && filename == "index.html")
        {
            using var reader = new StreamReader(stream);
            var html = await reader.ReadToEndAsync(context.RequestAborted);
            html = AdminPage(context)
                ? html.Replace("src=\"/editor.js\"", "src=\"/admin/editor.js\"")
                : html.Replace("<body>", "<body class=\"player-page\">")
                    .Replace("<script src=\"/editor.js\" defer></script>", "");
            if (PlayersOnly) html = html.Replace("data-view=\"admin\"", "data-view=\"admin\" hidden");
            await context.Response.WriteAsync(html, context.RequestAborted);
            return;
        }
        await stream.CopyToAsync(context.Response.Body, context.RequestAborted);
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        _shutdown.Dispose();
        _actionLock.Dispose();
        _attempts.Dispose();
        _playerRequests?.Dispose();
        _ownedSteamHttp?.Dispose();
    }
}
