using System.IO.Compression;
using System.Text.RegularExpressions;
using AssettoServer.RaceControl.Core.Content;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Net.Http.Headers;

namespace AssettoServer.RaceControl.Core.Web;

internal static class WebContentInstaller
{
    internal const long MaxUpload = 1024L * 1024 * 1024;
    internal static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".ini", ".lut", ".acd", ".kn5", ".knh", ".ksanim", ".ai", ".json", ".rto", ".csv", ".txt",
        ".png", ".jpg", ".jpeg", ".dds", ".bank", ".vao-patch", ".bin", ".map", ".bmp", ".tga",
    };

    internal static bool SafePart(string part) =>
        part.Length is > 0 and <= 160 && part[0] != '.' && part == part.Trim() && !part.EndsWith('.')
        && !Regex.IsMatch(part, @"[<>:""/\\|?*\x00-\x1f]|^(CON|PRN|AUX|NUL|COM[1-9]|LPT[1-9])(\.|$)",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    // Stage outside the scanned tree. Only promote a complete new folder, never merge into existing content.
    public static async Task InstallAsync(string root, Stream body, CancellationToken token, string? boundary = null)
    {
        string work = Path.Combine(root, ".asrc-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(work);
        try
        {
            string? item = null;
            string? category = null;
            long remaining = 2 * MaxUpload;
            byte[] buffer = new byte[65536];
            int entries = 0;
            async Task Extract(string path, Stream input, long? length)
            {
                token.ThrowIfCancellationRequested();
                if (++entries > 10000) throw new EditorError("Transfer at most 10,000 files per folder.");
                path = path.Replace('\\', '/');
                bool directory = path.EndsWith('/');
                var parts = (directory ? path[..^1] : path).Split('/');
                if (parts.Length > 16 || parts.Any(part => !SafePart(part)))
                    throw new EditorError("Invalid content path.");
                if (directory && path is "content/" or "content/cars/" or "content/tracks/") return;
                if (parts.Length < (directory ? 3 : 4) || parts[0] != "content" || parts[1] is not ("cars" or "tracks")
                    || !Regex.IsMatch(parts[2], @"^[a-zA-Z0-9_-]+$") || (item ??= parts[2]) != parts[2]
                    || (category ??= parts[1]) != parts[1])
                    throw new EditorError("Include just one content/cars/id or content/tracks/id directory.");
                if (directory) return;
                if (!Extensions.Contains(Path.GetExtension(path))) throw new EditorError("Unsupported file type.");
                if (length > remaining) throw new EditorError("Content exceeds 2 GiB.");
                string output = Path.Combine(work, path);
                Directory.CreateDirectory(Path.GetDirectoryName(output)!);
                await using var target = new FileStream(output, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                int count;
                while ((count = await input.ReadAsync(buffer, token)) > 0)
                {
                    if ((remaining -= count) < 0) throw new EditorError("Content exceeds 2 GiB.");
                    await target.WriteAsync(buffer.AsMemory(0, count), token);
                }
                if (length.HasValue && target.Length != length) throw new EditorError("Incomplete ZIP entry.");
            }

            if (boundary != null)
            {
                var reader = new MultipartReader(boundary, body);
                while (await reader.ReadNextSectionAsync(token) is { } section)
                {
                    var header = section.GetContentDispositionHeader();
                    if (header == null || !header.IsFileDisposition()) throw new EditorError("Expected a file.");
                    string path = Uri.UnescapeDataString(HeaderUtilities.RemoveQuotes(header.FileName).ToString());
                    await Extract(path, section.Body, null);
                }
            }
            else
            {
                await using var file = new FileStream(Path.Combine(work, "upload.zip"), FileMode.CreateNew,
                    FileAccess.ReadWrite, FileShare.None, 65536, FileOptions.Asynchronous);
                await body.CopyToAsync(file, token);
                file.Position = 0;
                using var zip = new ZipArchive(file, ZipArchiveMode.Read);
                foreach (var entry in zip.Entries)
                {
                    if ((entry.ExternalAttributes >> 16 & 0xF000) == 0xA000
                        || (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0)
                        throw new EditorError("Invalid archive link.");
                    using var input = entry.Open();
                    await Extract(entry.FullName, input, entry.Length);
                }
            }

            if (item == null || category == null || !Directory.Exists(Path.Combine(work, "content")))
                throw new EditorError("No content files found.");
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
