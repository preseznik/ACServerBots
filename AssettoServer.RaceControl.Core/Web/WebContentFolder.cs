using System.IO.Compression;

namespace AssettoServer.RaceControl.Core.Web;

// A track and all its layouts share one physical directory.
internal sealed class WebContentFolder
{
    private readonly string _directory;
    private readonly string _prefix;
    private readonly string? _preview;

    public WebContentFolder(WebEventState host, string kind, string id)
    {
        if (!host.CanInstall || kind is not ("cars" or "tracks") || string.IsNullOrEmpty(id)
            || !WebContentInstaller.SafePart(id))
            throw new EditorError("Invalid content folder.");
        var car = kind == "cars" ? host.Catalog.Cars.FirstOrDefault(c => c.Id == id) : null;
        var tracks = host.Catalog.Tracks.Where(t => kind == "tracks" && t.TrackId == id).ToArray();
        _directory = Path.Combine(host.Preset.AssettoCorsaRoot, "content", kind, id);
        _prefix = $"content/{kind}/{id}/";
        if ((car?.RootPath ?? tracks.FirstOrDefault()?.RootPath) != _directory)
            throw new EditorError("This folder is not in the dedicated server library. Rescan content.");
        _preview = car?.Skins.Select(s => s.PreviewPath).FirstOrDefault(p => p != null) ?? car?.BadgePath
                   ?? tracks.Select(t => t.PreviewPath ?? t.OutlinePath).FirstOrDefault(p => p != null);
        var current = new DirectoryInfo(_directory);
        for (int i = 0; i < 3; i++)
        {
            CheckLocal(current);
            current = current.Parent!;
        }
    }

    private static void CheckLocal(FileSystemInfo entry)
    {
        if (!entry.Exists || entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
            throw new EditorError("Linked or missing content cannot be managed here.");
    }

    public string? Preview()
    {
        if (_preview == null || Path.GetExtension(_preview).ToLowerInvariant() is not (".png" or ".jpg" or ".jpeg"))
            return null;
        string path = _directory;
        foreach (string part in Path.GetRelativePath(_directory, _preview).Split(Path.DirectorySeparatorChar))
        {
            if (!WebContentInstaller.SafePart(part)) return null;
            path = Path.Combine(path, part);
            CheckLocal(Directory.Exists(path) ? new DirectoryInfo(path) : new FileInfo(path));
        }
        return new FileInfo(path).Length <= 8 * 1024 * 1024 ? path : null;
    }

    private IEnumerable<FileSystemInfo> Walk(DirectoryInfo directory, CancellationToken token)
    {
        foreach (var child in directory.EnumerateFileSystemInfos())
        {
            token.ThrowIfCancellationRequested();
            CheckLocal(child);
            if (child.Name.Contains('\\')) throw new EditorError("Invalid content filename.");
            yield return child;
            if (child is DirectoryInfo sub)
                foreach (var nested in Walk(sub, token)) yield return nested;
        }
    }

    public async Task BackupAsync(Stream output, CancellationToken token)
    {
        await using var zip = await ZipArchive.CreateAsync(output, ZipArchiveMode.Create, true, null, token);
        foreach (var entry in Walk(new DirectoryInfo(_directory), token))
        {
            token.ThrowIfCancellationRequested();
            string path = _prefix + Path.GetRelativePath(_directory, entry.FullName).Replace('\\', '/');
            if (entry is DirectoryInfo) { zip.CreateEntry(path + "/"); continue; }
            await using var source = File.OpenRead(entry.FullName);
            await using var target = await zip.CreateEntry(path, CompressionLevel.Fastest).OpenAsync(token);
            await source.CopyToAsync(target, token);
        }
    }

    public void Delete(string confirmation, CancellationToken token)
    {
        if (confirmation != _prefix.TrimEnd('/')) throw new EditorError("Confirm the exact folder before deleting.");
        foreach (var _ in Walk(new DirectoryInfo(_directory), token)) { }
        token.ThrowIfCancellationRequested();
        Directory.Delete(_directory, recursive: true);
    }
}
