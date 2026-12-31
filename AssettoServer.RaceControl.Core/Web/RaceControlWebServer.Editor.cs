using System.Text.Json;
using AssettoServer.RaceControl.Core.Content;
using AssettoServer.RaceControl.Core.Storage;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Net.Http.Headers;

namespace AssettoServer.RaceControl.Core.Web;

public sealed partial class RaceControlWebServer
{
    private void MapEditor(WebApplication app)
    {
        app.MapGet("/editor.js", context => WriteAssetAsync(context, "editor.js", "text/javascript; charset=utf-8"));
        app.MapGet("/api/v1/network", ReadNetwork);
        app.MapGet("/api/v1/editor", (HttpContext context, Guid? id) => ReadEditor(context, id, false));
        app.MapGet("/api/v1/content", (HttpContext context) => ReadEditor(context, null, true));
        app.MapGet("/api/v1/content/{kind}/{id}/{action}", ReadFolder);
        app.MapPost("/api/v1/editor/{operation}", EditAsync);
    }

    private WebEventState EventState()
    {
        var host = (_control as IWebEventHost)?.ReadEvent();
        if (host == null || !WebEventEditor.Supported(host.Preset))
            throw new EditorError("Open a racing event without desktop download review and wait for the host to finish loading.");
        return host;
    }

    private IResult ReadEditor(HttpContext context, Guid? id, bool content)
    {
        if (!IsAdminRequest(context)) return Results.StatusCode(403);
        try
        {
            var host = EventState();
            return Results.Ok(content ? WebEventEditor.Content(host) : new WebEventEditor(_paths).Describe(host, id));
        }
        catch (EditorError error) { return Results.Conflict(new { message = error.Message }); }
    }

    private async Task<IResult> ReadFolder(HttpContext context, string kind, string id, string action)
    {
        if (!IsAdminRequest(context)) return Results.StatusCode(403);
        try
        {
            var host = EventState();
            if (!host.CanInstall) return Results.StatusCode(403);
            var folder = new WebContentFolder(host, kind, id);
            if (action == "preview" && folder.Preview() is { } path)
                return Results.File(path, path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ? "image/png" : "image/jpeg");
            if (action != "backup") return Results.NotFound();
            // Finish and close the ZIP before sending any bytes. A failed backup must never
            // look like a successful download. The response disposes the temporary file.
            if (!await _actionLock.WaitAsync(0, context.RequestAborted))
                return Results.Conflict(new { message = "Another web action is already running." });
            try
            {
                var name = Path.Combine(host.Preset.AssettoCorsaRoot, ".asrc-" + Guid.NewGuid().ToString("N"));
                var file = new FileStream(name, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
                    65536, FileOptions.Asynchronous | FileOptions.DeleteOnClose);
                context.Response.RegisterForDispose(file);
                await folder.BackupAsync(file, context.RequestAborted);
                file.Position = 0;
                return Results.Stream(file, "application/zip", $"{kind}-{id}.zip");
            }
            finally { _actionLock.Release(); }
        }
        catch (EditorError error) { return Results.Conflict(new { message = error.Message }); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return Results.Conflict(new { message = "Cannot read this content folder." });
        }
    }

    private sealed record GridFill(int Count, string? ClassName);
    private sealed record DeleteFolder(string Kind, string Id, string Confirmation);

    private async Task<IResult> EditAsync(HttpContext context, string operation, CancellationToken token)
    {
        if (!IsAdminRequest(context)) return Results.StatusCode(403);
        if (operation is not ("network" or "players" or "check-network" or "save" or "manage-preset" or "apply" or "populate" or "rescan" or "install" or "upload" or "delete"))
            return Results.NotFound();
        if (!await _actionLock.WaitAsync(0, token))
            return Results.Conflict(new { message = "Another web action is already running." });

        bool accepted = false;
        IEnumerable<string> Registered(Guid id) => _registrations?.List(id).Select(r => r.SteamId) ?? [];
        async Task<T> Read<T>() where T : class
        {
            if (!context.Request.HasJsonContentType()) throw new EditorError("A JSON request is required.");
            return await context.Request.ReadFromJsonAsync<T>(token) ?? throw new EditorError("Missing request.");
        }
        try
        {
            long limit = operation switch
            {
                "install" => WebContentInstaller.MaxUpload,
                "upload" => 2 * WebContentInstaller.MaxUpload + 32 * 1024 * 1024,
                _ => 1024 * 1024
            };
            if (context.Request.ContentLength > limit) return Results.StatusCode(413);
            if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size)
                size.MaxRequestBodySize = limit;

            var host = EventState();
            var editor = new WebEventEditor(_paths);
            object response;
            switch (operation)
            {
                case "players":
                    if (_adminKey == null || !PrivateControl) return Results.StatusCode(403);
                    await ConfigurePlayersAsync(await Read<PlayerWebsite>(), host);
                    response = DescribeNetwork(host);
                    break;
                case "check-network":
                    if (!PrivateControl) return Results.StatusCode(403);
                    if (!_control.GetState().CanStopServer || host.RunningHosting == null)
                        throw new EditorError("Start a live race server before testing connectivity.");
                    var check = await host.RunningHosting.CheckLocalAsync();
                    if (EventState().RunningHosting != host.RunningHosting)
                        throw new EditorError("The server changed. Test again.");
                    response = check;
                    break;
                case "network":
                    if (!PrivateControl) return Results.StatusCode(403);
                    if (!host.Stopped) throw new EditorError("Stop the server before changing network settings.");
                    var edit = await Read<WebNetwork>();
                    if (edit.Automatic && _adminKey == null)
                        throw new EditorError("Automatic binding requires a dedicated host.");
                    if (edit.Revision != NetworkRevision(host)) throw new EditorError("Host settings changed. Reload Network.");
                    var next = host.Preset.ForStaging();
                    next.Network = edit.Apply(next.Network, _options.Port);
                    if (_website.Enabled) _website.CheckPorts(_options.Port, next.Network);
                    WebEventEditor.Validate(next, host.Catalog, Registered);
                    if (!((IWebEventHost)_control).TryApplyEvent(host.Revision, next, host.Catalog, edit.AutoStart))
                        throw new EditorError("Host settings changed. Reload Network.");
                    response = DescribeNetwork(EventState());
                    break;
                case "save":
                    var id = editor.Save(host, await Read<WebSave>(), Registered);
                    response = editor.Describe(host, id);
                    break;
                case "manage-preset":
                    response = editor.Manage(await Read<WebPresetAction>());
                    break;
                case "apply":
                    var selection = await Read<WebApply>();
                    var preset = editor.ForActivation(host, selection, Registered);
                    if (!((IWebEventHost)_control).TryApplyEvent(selection.HostRevision, preset, host.Catalog))
                        throw new EditorError("The host changed. Reload the event.");
                    response = editor.Describe(EventState(), selection.Id);
                    break;
                case "populate":
                    var fill = await Read<GridFill>();
                    if (fill.Count is < 2 or > 254) throw new EditorError("Choose between 2 and 254 slots.");
                    var category = string.IsNullOrWhiteSpace(fill.ClassName)
                        ? GridPopulationCategory.Any : GridPopulationCategory.Class;
                    var result = new GridPopulationService().Populate(host.Catalog, new(fill.Count, category, fill.ClassName));
                    if (result.Slots.Count == 0) throw new EditorError("No matching cars are ready for bots.");
                    response = result.Slots;
                    break;
                default:
                    if (!host.Stopped) throw new EditorError("Stop the server before changing content.");
                    var root = host.Preset.AssettoCorsaRoot;
                    if (operation != "rescan" && !host.CanInstall) return Results.StatusCode(403);
                    if (operation == "delete")
                    {
                        var request = await Read<DeleteFolder>();
                        new WebContentFolder(host, request.Kind, request.Id).Delete(request.Confirmation, token);
                    }
                    if (operation is "install" or "upload")
                    {
                        if (context.Request.ContentLength is not > 0) return Results.StatusCode(411);
                        string? boundary = null;
                        if (operation == "upload")
                        {
                            if (!MediaTypeHeaderValue.TryParse(context.Request.ContentType, out var type)
                                || type.MediaType != "multipart/form-data"
                                || HeaderUtilities.RemoveQuotes(type.Boundary).Value is not { Length: > 0 and <= 128 } value)
                                throw new EditorError("Expected a folder upload.");
                            boundary = value;
                        }
                        await WebContentInstaller.InstallAsync(root, context.Request.Body, token, boundary);
                    }
                    var catalog = await new AcContentScanner(_paths.PackageRoot).ScanAsync(root, token);
                    if (!((IWebEventHost)_control).TryApplyEvent(host.Revision, null, catalog))
                        throw new EditorError("The host changed. Stop the server and rescan.");
                    response = WebEventEditor.Content(EventState());
                    break;
            }
            accepted = true;
            return Results.Ok(response);
        }
        catch (PresetConflict error)
        {
            return Results.Conflict(new { message = error.Message, overwrite = error.Target.Version, error.Target.Name });
        }
        catch (PresetError error) { return Results.Conflict(new { message = error.Message }); }
        catch (EditorError error) { return Results.Conflict(new { message = error.Message }); }
        catch (Exception error) when (error is JsonException or InvalidDataException or ArgumentException)
        {
            return Results.BadRequest(new { message = "Invalid event data or archive." });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return Results.Conflict(new { message = "Check file permissions, free space and existing content." });
        }
        finally
        {
            _actionLock.Release();
            RecordAction(context, "Editor " + operation, accepted);
        }
    }
}
