using System.Text.Json;
using AssettoServer.RaceControl.Core.Content;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;

namespace AssettoServer.RaceControl.Core.Web;

public sealed partial class RaceControlWebServer
{
    private void MapEditor(WebApplication app)
    {
        app.MapGet("/editor.js", context => WriteAssetAsync(context, "editor.js", "text/javascript; charset=utf-8"));
        app.MapGet("/api/v1/editor", (HttpContext context, Guid? id) => ReadEditor(context, id, false));
        app.MapGet("/api/v1/content", (HttpContext context) => ReadEditor(context, null, true));
        app.MapPost("/api/v1/editor/{operation}", EditAsync);
    }

    private WebEventState EventState()
    {
        var host = (_control as IWebEventHost)?.ReadEvent();
        if (host == null || !WebEventEditor.Supported(host.Preset))
            throw new EditorError("Open a LAN racing event and wait for the host to finish loading.");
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

    private sealed record GridFill(int Count, string? ClassName);

    private async Task<IResult> EditAsync(HttpContext context, string operation, CancellationToken token)
    {
        if (!IsAdminRequest(context)) return Results.StatusCode(403);
        if (operation is not ("save" or "apply" or "populate" or "rescan" or "install")) return Results.NotFound();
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
            long limit = operation == "install" ? WebContentInstaller.MaxUpload : 1024 * 1024;
            if (context.Request.ContentLength > limit) return Results.StatusCode(413);
            if (context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size)
                size.MaxRequestBodySize = limit;

            var host = EventState();
            var editor = new WebEventEditor(_paths);
            object response;
            switch (operation)
            {
                case "save":
                    var id = editor.Save(host, await Read<WebSave>(), Registered);
                    response = editor.Describe(host, id);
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
                    if (operation == "install")
                    {
                        if (!host.CanInstall) return Results.StatusCode(403);
                        if (context.Request.ContentLength is not > 0) return Results.StatusCode(411);
                        await WebContentInstaller.InstallAsync(root, context.Request.Body, token);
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
