using System.Net;
using System.Net.Sockets;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Diagnostics;
using System.Text.Json;
using AssettoServer.RaceControl.Core.Infrastructure;
using AssettoServer.RaceControl.Core.Runtime;
using AssettoServer.RaceControl.Core.Web;
using NUnit.Framework;

namespace AssettoServer.RaceControl.Tests;

[TestFixture]
public sealed class RaceControlWebServerTests
{
    [Test]
    public void OptionsAcceptPrivateAddressesAndRejectPublicExposure()
    {
        Assert.Multiple(() =>
        {
            Assert.That(new RaceControlWebServerOptions(true, "127.0.0.1", 8772)
                .TryValidate(out _), Is.True);
            Assert.That(new RaceControlWebServerOptions(true, "192.168.1.25", 8772)
                .TryValidate(out _), Is.True);
            Assert.That(new RaceControlWebServerOptions(true, "8.8.8.8", 8772)
                .TryValidate(out _), Is.False);
            Assert.That(new RaceControlWebServerOptions(true, "0.0.0.0", 8772)
                .TryValidate(out _), Is.False);
            Assert.That(new RaceControlWebServerOptions(true, "127.0.0.1", 0)
                .TryValidate(out _), Is.False);
        });
    }

    [Test]
    public async Task ServesDashboardTelemetryAndProtectedActions()
    {
        using var factory = new TestContentFactory();
        var paths = new RaceControlPaths(factory.DataRoot);
        paths.EnsureCreated();
        var live = new LiveRaceControlClient(paths.WorkingInstanceDirectory);
        Directory.CreateDirectory(live.ControlDirectory);
        await File.WriteAllTextAsync(live.SnapshotPath, """
        {
          "schemaVersion": 2,
          "sequence": 42,
          "serverRunning": true,
          "isFps": true,
          "session": { "name": "Current match", "type": "TDM", "phase": "running",
            "timeLeftMilliseconds": 90000, "killLimit": 20,
            "team1Kills": 12, "team2Kills": 9 },
          "cars": [{ "sessionId": 1, "name": "Operative 02", "isBot": true,
            "isActive": true, "team": 2, "x": 1, "z": 2,
            "health": 80, "kills": 3, "deaths": 1 }]
        }
        """);
        await File.WriteAllTextAsync(live.TrackPath, """
        {
          "schemaVersion": 2, "track": "fire_pit", "isFpsArena": true,
          "minimumX": -10, "maximumX": 10, "minimumZ": -8, "maximumZ": 8,
          "arenaCellSize": 0.6, "arenaCells": [{ "x": 0, "z": 0 }], "points": []
        }
        """);

        int port = ReserveLoopbackPort();
        var control = new StubWebControl();
        await using var server = new RaceControlWebServer(
            new RaceControlWebServerOptions(true, "127.0.0.1", port), paths, control);
        await server.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(server.BrowserUrl) };
        (await LoginAsync(client, server.IssueDesktopCode()!)).EnsureSuccessStatusCode();

        string index = await client.GetStringAsync("/");
        using JsonDocument status = JsonDocument.Parse(await client.GetStringAsync("api/v1/status"));
        using JsonDocument track = JsonDocument.Parse(await client.GetStringAsync("api/v1/track"));
        var forbidden = await client.PostAsync("api/v1/actions/start-session", new ByteArrayContent([]));
        string token = status.RootElement.GetProperty("controlToken").GetString()!;
        client.DefaultRequestHeaders.Add("X-ASRC-Control", token);
        var accepted = await client.PostAsync("api/v1/actions/start-session", new ByteArrayContent([]));
        var environment = await client.PostAsJsonAsync("api/v1/environment",
            new RaceControlWebEnvironmentRequest(19, 18 * 60 * 60));

        Assert.Multiple(() =>
        {
            Assert.That(index, Does.Contain("AssettoServer Race Control"));
            Assert.That(index, Does.Contain("LIVE SESSION"));
            Assert.That(index, Does.Contain("id=\"environment-panel\""));
            Assert.That(index, Does.Contain("id=\"selected-player-panel\""));
            Assert.That(index, Does.Contain("id=\"preset-match-type\""));
            Assert.That(index, Does.Contain("id=\"preset-start-policy\""));
            Assert.That(index, Does.Contain("id=\"preset-mutators\""));
            Assert.That(index, Does.Contain("class=\"map-card panel collapsible\""));
            Assert.That(status.RootElement.GetProperty("role").GetString(), Is.EqualTo("admin"), "the authenticated operator is admin");
            Assert.That(status.RootElement.GetProperty("live").GetProperty("sequence").GetInt64(), Is.EqualTo(42));
            Assert.That(status.RootElement.GetProperty("launcher").GetProperty("eventName").GetString(), Is.EqualTo("Test Deathmatch"));
            Assert.That(status.RootElement.GetProperty("launcher").GetProperty("fpsMatchType").GetString(), Is.EqualTo("TDM"));
            Assert.That(status.RootElement.GetProperty("launcher").GetProperty("fpsStartPolicy").GetString(), Is.EqualTo("Wait for first human"));
            Assert.That(status.RootElement.GetProperty("launcher").GetProperty("fpsMutators").GetString(), Is.EqualTo("Infinite sprint"));
            Assert.That(status.RootElement.GetProperty("launcher").GetProperty("joinAddress").GetString(), Is.EqualTo("192.168.1.10:8081"));
            Assert.That(status.RootElement.GetProperty("launcher").GetProperty("joinLink").GetString(),
                Is.EqualTo("acmanager://race/online/join?ip=192.168.1.10&httpPort=8081"));
            Assert.That(track.RootElement.GetProperty("track").GetString(), Is.EqualTo("fire_pit"));
            Assert.That(forbidden.StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
            Assert.That(accepted.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(environment.StatusCode, Is.EqualTo(HttpStatusCode.OK));
            Assert.That(control.LastAction, Is.EqualTo(RaceControlWebAction.StartSession));
            Assert.That(control.LastEnvironment,
                Is.EqualTo(new RaceControlWebEnvironmentRequest(19, 18 * 60 * 60)));
        });
    }

    [Test]
    public async Task StopCancelsAnInFlightDashboardActionPromptly()
    {
        using var factory = new TestContentFactory();
        var paths = new RaceControlPaths(factory.DataRoot);
        paths.EnsureCreated();
        int port = ReserveLoopbackPort();
        var control = new BlockingWebControl();
        await using var server = new RaceControlWebServer(
            new RaceControlWebServerOptions(true, "127.0.0.1", port), paths, control);
        await server.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(server.BrowserUrl) };
        (await LoginAsync(client, server.IssueDesktopCode()!)).EnsureSuccessStatusCode();
        using JsonDocument status = JsonDocument.Parse(await client.GetStringAsync("api/v1/status"));
        client.DefaultRequestHeaders.Add("X-ASRC-Control",
            status.RootElement.GetProperty("controlToken").GetString()!);

        Task<HttpResponseMessage> request = client.PostAsync(
            "api/v1/actions/start-session", new ByteArrayContent([]));
        await control.Started.Task.WaitAsync(TimeSpan.FromSeconds(2));
        var stopwatch = Stopwatch.StartNew();
        await server.StopAsync();
        stopwatch.Stop();
        try
        {
            using var _ = await request;
        }
        catch (Exception exception) when (exception is HttpRequestException
                                          or TaskCanceledException)
        {
            // The server intentionally aborted the request during application shutdown.
        }

        Assert.That(stopwatch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(2)),
            "A dashboard request must not retain the desktop process during shutdown");
    }

    private static async Task<HttpResponseMessage> LoginAsync(HttpClient client, string code)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "auth/admin");
        request.Headers.Add("X-ASRC-Admin", code);
        return await client.SendAsync(request);
    }

    [Test]
    public async Task AdminAccessRequiresSignInAndSessionBoundControlToken()
    {
        using var factory = new TestContentFactory();
        var paths = new RaceControlPaths(factory.DataRoot);
        var control = new StubWebControl();
        await using var server = new RaceControlWebServer(new(true, "127.0.0.1", ReserveLoopbackPort()), paths, control);
        await server.StartAsync();
        using var first = new HttpClient { BaseAddress = new Uri(server.BrowserUrl) };
        using var second = new HttpClient { BaseAddress = first.BaseAddress };
        using var status = JsonDocument.Parse(await first.GetStringAsync("api/v1/status"));
        Assert.That(status.RootElement.GetProperty("role").GetString(), Is.EqualTo("visitor"));
        Assert.That(status.RootElement.GetProperty("controlToken").GetString(), Is.Null);
        Assert.That((await first.GetAsync("api/v1/admin")).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        const string action = "api/v1/actions/stop-server";
        Assert.That((await first.PostAsync(action, null)).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        string code = server.IssueDesktopCode()!;
        Assert.That((await LoginAsync(first, "bad")).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        var login = await LoginAsync(first, code);
        Assert.That(login.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(login.Headers.GetValues("Set-Cookie").Single().ToLowerInvariant(),
            Does.Contain("httponly").And.Contain("samesite=strict"));
        Assert.That((await LoginAsync(second, code)).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That((await LoginAsync(second, server.IssueDesktopCode()!)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        using var auth = JsonDocument.Parse(await first.GetStringAsync("api/v1/status"));
        var token = auth.RootElement.GetProperty("controlToken").GetString();
        first.DefaultRequestHeaders.Add("X-ASRC-Control", token);
        second.DefaultRequestHeaders.Add("X-ASRC-Control", token);
        Assert.That((await second.PostAsync(action, null)).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        first.DefaultRequestHeaders.Add("Origin", "https://other.invalid");
        Assert.That((await first.PostAsync(action, null)).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        first.DefaultRequestHeaders.Remove("Origin");
        first.DefaultRequestHeaders.Add("X-Forwarded-For", "127.0.0.1");
        Assert.That((await first.PostAsync(action, null)).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        first.DefaultRequestHeaders.Remove("X-Forwarded-For");
        Assert.That(control.LastAction, Is.Null);
        Assert.That((await first.PostAsync(action, null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        first.DefaultRequestHeaders.Add("X-ASRC-Session", token);
        Assert.That((await first.PostAsync("auth/logout", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That((await first.PostAsync(action, null)).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That((await first.GetAsync("api/v1/admin")).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
    }

    [Test]
    public async Task DedicatedHostLimitsLoginAttemptsAndRejectsOtherHostnames()
    {
        using var factory = new TestContentFactory();
        var paths = new RaceControlPaths(factory.DataRoot);
        var config = new RaceControlWebServerOptions(true, "127.0.0.1", ReserveLoopbackPort());
        await using var server = new RaceControlWebServer(config, paths, new StubWebControl(), adminKey: new string('a', 64));
        await server.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(server.BrowserUrl + "admin/") };
        client.DefaultRequestHeaders.Host = "other.invalid";
        Assert.That((await client.GetAsync("api/v1/status")).StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        client.DefaultRequestHeaders.Host = null;
        Assert.That(server.IssueDesktopCode(), Is.Null);
        for (int i = 0; i < 8; i++)
            Assert.That((await LoginAsync(client, "wrong")).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That((await LoginAsync(client, new string('a', 64))).StatusCode, Is.EqualTo(HttpStatusCode.TooManyRequests));
    }

    [Test]
    public void DedicatedLanCannotStartWithoutHttps()
    {
        using var factory = new TestContentFactory();
        var config = new RaceControlWebServerOptions(true, "192.168.1.25", 8772);
        Assert.Throws<InvalidOperationException>(() => new RaceControlWebServer(config,
            new RaceControlPaths(factory.DataRoot), new StubWebControl(), adminKey: new string('a', 64)));
    }

    internal static X509Certificate2 LoopbackCertificate(string? hostname = null)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=Race Control", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var names = new SubjectAlternativeNameBuilder();
        names.AddIpAddress(IPAddress.Loopback);
        if (hostname != null) names.AddDnsName(hostname);
        request.CertificateExtensions.Add(names.Build());
        using var generated = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1));
        return X509CertificateLoader.LoadPkcs12(generated.Export(X509ContentType.Pfx, ""), "");
    }

    [Test]
    public async Task DedicatedHttpsSeparatesSpectatorsFromKeyAuthenticatedAdmins()
    {
        using var factory = new TestContentFactory();
        using var cert = LoopbackCertificate();
        var config = new RaceControlWebServerOptions(true, "127.0.0.1", ReserveLoopbackPort()) { Certificate = cert };
        Assert.That((config with { BindAddress = "192.168.1.25" }).TryValidate(out _), Is.False);
        string secret = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        await using var server = new RaceControlWebServer(config, new RaceControlPaths(factory.DataRoot),
            new StubWebControl(), adminKey: secret);
        await server.StartAsync();
        using var client = new HttpClient(new HttpClientHandler
        {
            UseProxy = false,
            ServerCertificateCustomValidationCallback = (_, peer, _, _) => cert.Equals(peer),
        }) { BaseAddress = new Uri(server.BrowserUrl + "admin/") };
        Assert.That(client.BaseAddress.Scheme, Is.EqualTo("https"));
        Assert.That(await client.GetStringAsync("/"), Does.Contain("player-page").And.Contain("app.js").And.Not.Contain("editor.js"));
        Assert.That(await client.GetStringAsync("/admin"), Does.Contain("signin.js").And.Not.Contain("app.js"));
        Assert.That(await client.GetStringAsync("/admin/"), Does.Contain("Where do I find my admin key?")
            .And.Contain("Copy admin key").And.Contain("install.sh --show-admin-key").And.Not.Contain(secret));
        foreach (var path in new[] { "status", "event", "me", "overview", "track" })
            (await client.GetAsync("/api/v1/" + path)).EnsureSuccessStatusCode();
        foreach (var path in new[] { "app.js", "editor.js", "api/v1/status", "api/v1/health", "api/v1/me",
            "api/v1/content/cars/car_one/backup", "api/v1/content/tracks/test_track/preview",
            "api/v1/media", "api/v1/event", "api/v1/overview", "api/v1/track", "api/v1/admin", "auth/steam/login" })
            Assert.That((await client.GetAsync(path)).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized), path);
        const string action = "api/v1/actions/stop-server";
        Assert.That((await client.PostAsync(action, null)).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That((await LoginAsync(client, "wrong")).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        client.DefaultRequestHeaders.Add("Origin", server.BrowserUrl.Replace("https:", "http:").TrimEnd('/'));
        Assert.That((await LoginAsync(client, secret)).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        client.DefaultRequestHeaders.Remove("Origin");
        client.DefaultRequestHeaders.Add("Origin", server.BrowserUrl.TrimEnd('/'));
        var login = await LoginAsync(client, secret);
        Assert.That(login.StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That(login.Headers.GetValues("Set-Cookie").Single().ToLowerInvariant(),
            Does.StartWith("__host-").And.Contain("secure").And.Contain("httponly").And.Contain("samesite=strict"));
        Assert.That(await client.GetStringAsync("/admin"), Does.Contain("/admin/editor.js"));
        Assert.That(await client.GetStringAsync("/api/v1/status"), Does.Contain("\"controlToken\":null"));
        Assert.That(await client.GetStringAsync("/api/v1/me"), Does.Contain("\"role\":\"visitor\""));
        foreach (var path in new[] { "admin", "content", "editor", "network" })
            Assert.That((await client.GetAsync("/api/v1/" + path)).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
        Assert.That((await client.GetAsync("api/v1/content/cars/car_one/backup")).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That((await client.PostAsync("api/v1/editor/delete", null)).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That((await client.PostAsync("api/v1/editor/upload", null)).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        Assert.That((await client.PostAsync(action, null)).StatusCode, Is.EqualTo(HttpStatusCode.Forbidden));
        using var status = JsonDocument.Parse(await client.GetStringAsync("api/v1/status"));
        var token = status.RootElement.GetProperty("controlToken").GetString();
        client.DefaultRequestHeaders.Add("X-ASRC-Control", token);
        Assert.That((await client.PostAsync(action, null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        client.DefaultRequestHeaders.Add("X-ASRC-Session", token);
        Assert.That((await client.PostAsync("auth/logout", null)).StatusCode, Is.EqualTo(HttpStatusCode.OK));
        Assert.That((await client.GetAsync("api/v1/status")).StatusCode, Is.EqualTo(HttpStatusCode.Unauthorized));
    }

    private static int ReserveLoopbackPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private sealed class StubWebControl : IRaceControlWebControl
    {
        public RaceControlWebAction? LastAction { get; private set; }
        public RaceControlWebEnvironmentRequest? LastEnvironment { get; private set; }

        public RaceControlWebControlState GetState() => new(
            "Test Deathmatch", "Test Server", "FPS", "MATCH", "fire_pit", "", "Blocks",
            "RUNNING", "Ready", false, false, true, true, true, true, true,
            "TDM", "Infinite sprint", "Wait for first human",
            "Players join at 192.168.1.10:8081.", "192.168.1.10:8081",
            "acmanager://race/online/join?ip=192.168.1.10&httpPort=8081");

        public Task<RaceControlWebActionResult> ExecuteAsync(RaceControlWebAction action,
            CancellationToken cancellationToken = default)
        {
            LastAction = action;
            return Task.FromResult(RaceControlWebActionResult.Success("Accepted."));
        }

        public Task<RaceControlWebActionResult> SetEnvironmentAsync(
            RaceControlWebEnvironmentRequest request,
            CancellationToken cancellationToken = default)
        {
            LastEnvironment = request;
            return Task.FromResult(RaceControlWebActionResult.Success("Environment accepted."));
        }
    }

    private sealed class BlockingWebControl : IRaceControlWebControl
    {
        public TaskCompletionSource Started { get; } = new(
            TaskCreationOptions.RunContinuationsAsynchronously);

        public RaceControlWebControlState GetState() => new(
            "Shutdown test", "Test Server", "FPS", "MATCH", "fire_pit", "", "Blocks",
            "RUNNING", "Ready", false, false, true, true, true, true, true);

        public async Task<RaceControlWebActionResult> ExecuteAsync(RaceControlWebAction action,
            CancellationToken cancellationToken = default)
        {
            Started.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return RaceControlWebActionResult.Success("Unreachable");
        }

        public Task<RaceControlWebActionResult> SetEnvironmentAsync(
            RaceControlWebEnvironmentRequest request,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(RaceControlWebActionResult.Success("Accepted."));
    }
}
