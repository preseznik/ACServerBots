using System.IO.Compression;
using System.Text.RegularExpressions;
using AssettoServer.RaceControl.Core.Content;

namespace AssettoServer.RaceControl.Core.Web;

internal static class WebContentInstaller
{
    internal const long MaxUpload = 1024L * 1024 * 1024;
    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".ini", ".lut", ".acd", ".kn5", ".knh", ".ksanim", ".ai", ".json", ".rto", ".csv", ".txt",
        ".png", ".jpg", ".jpeg", ".dds", ".bank", ".vao-patch", ".bin", ".map", ".bmp", ".tga",
    };

    private static bool SafePart(string part) =>
        part.Length is > 0 and <= 160 && part[0] != '.' && part == part.Trim() && !part.EndsWith('.')
        && !Regex.IsMatch(part, @"[<>:""/\\|?*\x00-\x1f]|^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\.|$)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // Stage outside the scanned tree. Only promote a complete new folder, never merge into existing content.
    public static async Task InstallAsync(string root, Stream body, CancellationToken token)
    {
        string work = Path.Combine(root, ".asrc-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            await using var file = new FileStream(Path.Combine(work, "upload.zip"), FileMode.CreateNew,
                FileAccess.ReadWrite, FileShare.None, 65536, FileOptions.Asynchronous);
            await body.CopyToAsync(file, token);
            file.Position = 0;
            using var zip = new ZipArchive(file, ZipArchiveMode.Read);
            if (zip.Entries.Count is < 1 or > 10000) throw new EditorError("Use a ZIP with 1 to 10,000 entries.");
            string? item = null;
            string? category = null;
            long remaining = 2 * MaxUpload;
            byte[] buffer = new byte[65536];
            foreach (var entry in zip.Entries)
            {
                token.ThrowIfCancellationRequested();
                string path = entry.FullName.Replace('\\', '/');
                bool directory = path.EndsWith('/');
                var parts = (directory ? path[..^1] : path).Split('/');
                if (parts.Length > 16 || parts.Any(part => !SafePart(part))
                    || (entry.ExternalAttributes >> 16 & 0xF000) == 0xA000
                    || (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0)
                    throw new EditorError("Invalid archive path or link.");
                if (directory && path is "content/" or "content/cars/" or "content/tracks/") continue;
                if (parts.Length < (directory ? 3 : 4) || parts[0] != "content" || parts[1] is not ("cars" or "tracks")
                    || !Regex.IsMatch(parts[2], @"^[a-zA-Z0-9_-]+$") || (item ??= parts[2]) != parts[2]
                    || (category ??= parts[1]) != parts[1])
                    throw new EditorError("Include just one content/cars/id or content/tracks/id directory.");
                if (directory) continue;
                if (!Extensions.Contains(Path.GetExtension(path))) throw new EditorError("Unsupported file type in ZIP.");
                if (entry.Length > remaining) throw new EditorError("Expanded ZIP exceeds 2 GiB.");
                string output = Path.Combine(work, path);
                Directory.CreateDirectory(Path.GetDirectoryName(output)!);
                await using var target = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                using var input = entry.Open();
                int count;
                while ((count = await input.ReadAsync(buffer, token)) > 0)
                {
                    if ((remaining -= count) < 0) throw new EditorError("Expanded ZIP exceeds 2 GiB.");
                    await target.WriteAsync(buffer.AsMemory(0, count), token);
                }
                if (target.Length != entry.Length) throw new EditorError("Incomplete ZIP entry.");
            }

            if (item == null || category == null || !Directory.Exists(Path.Combine(work, "content")))
                throw new EditorError("Empty content archive.");
            var scan = await new AcContentScanner().ScanAsync(work, token);
            bool valid = category == "cars"
                ? scan.Cars.Any(c => c.Id == item && c.HasPhysics && c.Skins.Count != 0)
                : scan.Tracks.Any(t => t.TrackId == item && t.HasModels);
            if (!valid) throw new EditorError("Include car physics and skins, or a track model.");
            string content = Path.Combine(root, "content");
            string parent = Path.Combine(content, category);
            if (new DirectoryInfo(content).Attributes.HasFlag(FileAttributes.ReparsePoint)
                || new DirectoryInfo(parent).Attributes.HasFlag(FileAttributes.ReparsePoint))
                throw new EditorError("Install only into an existing local content directory.");
            if (Directory.EnumerateFileSystemEntries(parent).Any(p =>
                string.Equals(Path.GetFileName(p), item, StringComparison.OrdinalIgnoreCase)))
                throw new EditorError("Already installed. Existing content cannot be overwritten.");
            token.ThrowIfCancellationRequested();
            Directory.Move(Path.Combine(work, "content", category, item), Path.Combine(parent, item));
        }
        finally { Directory.Delete(work, recursive: true); }
    }
}
