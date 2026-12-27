using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using AssettoServer.RaceControl.Core.Configuration;
using AssettoServer.RaceControl.Core.Content;

namespace AssettoServer.RaceControl.Core.Staging;

public sealed record DownloadSelection(IReadOnlyList<EventDownload> Items, int MiBPerSecond);

// Never take a path or a list of files to publish from a saved/imported preset.
public sealed class EventDownload
{
    private readonly List<FileInfo> _files = [];
    private byte[]? _generatedIndex;
    private string _acRoot = string.Empty;
    public string Id { get; }
    public string Name { get; }
    public bool IsTrack { get; }
    public bool UnpackedPhysics { get; private set; }
    public string? Version { get; private set; }
    public string? Unavailable { get; private set; }
    public long Bytes { get; private set; }
    public int FileCount => _files.Count + (_generatedIndex is null ? 0 : 1);

    private EventDownload(string id, string name, bool isTrack) => (Id, Name, IsTrack) = (id, name, isTrack);

    // Older base-game items predate the ks_ prefix. A mod's redistribution terms
    // still need to be checked by the host, even if its ID is not in this list.
    private static readonly HashSet<string> StockIds = new(StringComparer.OrdinalIgnoreCase)
    {
        "drift", "imola", "magione", "monza", "mugello", "spa", "trento-bondone",
        "abarth500", "abarth500_s1", "alfa_romeo_giulietta_qv", "alfa_romeo_giulietta_qv_le",
        "bmw_1m", "bmw_1m_s3", "bmw_m3_e30", "bmw_m3_e30_drift", "bmw_m3_e30_dtm", "bmw_m3_e30_gra",
        "bmw_m3_e30_s1", "bmw_m3_e92", "bmw_m3_e92_drift", "bmw_m3_e92_s1", "bmw_m3_gt2",
        "bmw_z4", "bmw_z4_drift", "bmw_z4_gt3", "bmw_z4_s1", "ferrari_312t", "ferrari_458",
        "ferrari_458_gt2", "ferrari_458_s3", "ferrari_599xxevo", "ferrari_f40", "ferrari_f40_s3",
        "ferrari_laferrari", "ktm_xbow_r", "lotus_2_eleven", "lotus_2_eleven_gt4", "lotus_49",
        "lotus_98t", "lotus_elise_sc", "lotus_elise_sc_s1", "lotus_elise_sc_s2", "lotus_evora_gtc",
        "lotus_evora_gte", "lotus_evora_gte_carbon", "lotus_evora_gx", "lotus_evora_s", "lotus_evora_s_s2",
        "lotus_exige_240", "lotus_exige_240_s3", "lotus_exige_s", "lotus_exige_s_roadster",
        "lotus_exige_scura", "lotus_exige_v6_cup", "lotus_exos_125", "lotus_exos_125_s1",
        "mclaren_mp412c", "mclaren_mp412c_gt3", "mercedes_sls", "mercedes_sls_gt3", "p4-5_2011",
        "pagani_huayra", "pagani_zonda_r", "ruf_yellowbird", "shelby_cobra_427sc", "tatuusfa1"
    };

    private static readonly HashSet<string> GameExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".kn5", ".knh", ".ksanim", ".acd", ".ai", ".ini", ".json", ".lut", ".rto", ".bank",
        ".png", ".jpg", ".jpeg", ".dds", ".tga", ".bmp", ".webp", ".gif", ".vao-patch",
        ".lua", ".fx", ".hlsl", ".ttf", ".otf", ".wav", ".ogg", ".mp3", ".csv", ".ksanim2"
    };

    private static readonly HashSet<string> ModTextFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "GUIDs.txt", "README.txt", "LICENSE.txt", "LICENCE.txt", "CREDITS.txt"
    };

    internal static IReadOnlyList<EventDownload> Inspect(string acRoot, RenderedServerConfiguration rendered,
        CancellationToken token, IReadOnlyDictionary<string, byte[]>? generatedIndexes = null)
    {
        var track = rendered.Track;
        var items = new List<EventDownload>();
        Add(new(track.TrackId, track.Name, true), track.RootPath, track.UiPath);
        foreach (var car in rendered.Cars)
            Add(new(car.Id, car.Name, false), car.RootPath, Path.Combine(car.RootPath, "ui", "ui_car.json"));
        return items;

        void Add(EventDownload item, string folder, string? metadata)
        {
            token.ThrowIfCancellationRequested();
            items.Add(item);
            try
            {
                item.Unavailable = item.Scan(acRoot, folder, metadata, token);
                if (item.UnpackedPhysics && generatedIndexes?.TryGetValue(item.Id, out var index) == true)
                {
                    if (File.Exists(Path.Combine(folder, "data", "proview_nodes.ini")))
                        item.Unavailable = "Physics changed during staging";
                    item._generatedIndex = index;
                    item.Bytes += index.Length;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                item.Unavailable = "Cannot read all files safely.";
            }
        }
    }

    private string? Scan(string acRoot, string folder, string? metadata, CancellationToken token)
    {
        if (Id.StartsWith("ks_", StringComparison.OrdinalIgnoreCase) || StockIds.Contains(Id))
            return "Base game or DLC";
        var parent = Path.Combine(acRoot, "content", IsTrack ? "tracks" : "cars");
        var root = new DirectoryInfo(folder);
        _acRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(acRoot));
        if (Id is "" or "." or ".." || Id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || !string.Equals(root.FullName, Path.GetFullPath(Path.Combine(parent, Id)), StringComparison.OrdinalIgnoreCase)
            || IsLink(root) || IsLink(root.Parent!) || IsLink(root.Parent!.Parent!))
            return "Outside the installed content folders or linked";

        string archive = Path.Combine(root.FullName, "data.acd");
        string data = Path.Combine(root.FullName, "data");
        UnpackedPhysics = !IsTrack && !File.Exists(archive);
        if (UnpackedPhysics && (!Directory.Exists(data) || IsLink(new DirectoryInfo(data))
            || !File.Exists(Path.Combine(data, "car.ini"))))
            return "Missing or linked physics data";

        var options = new EnumerationOptions
        {
            RecurseSubdirectories = true, IgnoreInaccessible = false,
            AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint
        };
        foreach (var file in root.EnumerateFiles("*", options))
        {
            token.ThrowIfCancellationRequested();
            if (!GameExtensions.Contains(file.Extension) && !ModTextFiles.Contains(file.Name))
                continue;
            var relative = Path.GetRelativePath(root.FullName, file.FullName);
            if (relative.Split(Path.DirectorySeparatorChar).Any(part => part.StartsWith('.')
                    || part.Equals("backup", StringComparison.OrdinalIgnoreCase)
                    || part.Equals("backups", StringComparison.OrdinalIgnoreCase)))
                continue;
            if (!IsTrack && !UnpackedPhysics && relative.StartsWith("data" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                continue; // A packed car may also contain a private working copy.
            _files.Add(file);
            Bytes += file.Length;
        }

        // A filtered-out file would make the download fail the server's folder checksum.
        if (UnpackedPhysics && Directory.GetFiles(data).Length != _files.Count(file =>
                data.Equals(file.DirectoryName, StringComparison.OrdinalIgnoreCase)))
            return "Unpacked physics contains files excluded from sharing";
        if (metadata == null || !_files.Any(file => file.FullName.Equals(metadata, StringComparison.OrdinalIgnoreCase))
            || !_files.Any(file => file.Extension.Equals(".kn5", StringComparison.OrdinalIgnoreCase))
            || !IsTrack && !UnpackedPhysics && !_files.Any(file => file.FullName.Equals(archive, StringComparison.OrdinalIgnoreCase)))
            return "Missing model, data or UI metadata";
        using var ui = AcContentScanner.LooseJson.TryRead(metadata);
        if (AcContentScanner.LooseJson.String(ui?.RootElement, "author")?.Contains("Kunos", StringComparison.OrdinalIgnoreCase) == true)
            return "Kunos content";
        Version = AcContentScanner.LooseJson.String(ui?.RootElement, "version")?.Trim();
        if (string.IsNullOrWhiteSpace(Version)) Version = null;
        return null;
    }

    private static bool IsLink(FileSystemInfo path) => (path.Attributes & FileAttributes.ReparsePoint) != 0;

    private sealed record Archive(string File, string? Version);

    internal static async Task<string> PackageAsync(string instance, string presetRoot, IReadOnlyList<EventDownload> candidates,
        DownloadSelection selection, IProgress<StagingProgress>? progress, CancellationToken token)
    {
        var items = candidates.Where(selection.Items.Contains).ToArray();
        if (items.Length == 0 || items.Length != selection.Items.Count || items.Any(item => item.Unavailable != null)
            || selection.MiBPerSecond is < 0 or > 100)
            throw new InvalidOperationException("Review the available downloads and upload limit again.");

        long total = items.Sum(item => item.Bytes);
        var drive = new DriveInfo(Path.GetPathRoot(instance)!);
        if (drive.AvailableFreeSpace < total)
            throw new IOException($"Allow {LegacyInstanceCatalog.FormatSize(total)} free for the selected ZIPs or select fewer mods.");

        var folder = Path.Combine(presetRoot, "cm_content");
        Directory.CreateDirectory(folder);
        var cars = new Dictionary<string, Archive>();
        Archive? track = null;
        long packed = 0;
        foreach (var item in items)
        {
            token.ThrowIfCancellationRequested();
            string type = item.IsTrack ? "track" : "car";
            string path = Path.Combine(folder, $"{type}-{item.Id}.zip");
            progress?.Report(new("Downloads", $"Packing {item.Id} ({LegacyInstanceCatalog.FormatSize(item.Bytes)})…", 0.95));
            await item.WriteZipAsync(path, token);
            packed += new FileInfo(path).Length;
            var archive = new Archive(Path.GetRelativePath(instance, path).Replace('\\', '/'), item.Version);
            if (item.IsTrack) track = archive;
            else cars.Add(item.Id, archive);
        }

        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };
        var settings = new { downloadPasswordOnly = true, downloadSpeedLimit = selection.MiBPerSecond * 1024L * 1024 };
        await File.WriteAllTextAsync(Path.Combine(presetRoot, "cm_wrapper_params.json"), JsonSerializer.Serialize(settings), token);
        // Publish the manifest last. An interrupted pack must never advertise a partial ZIP.
        var content = new { cars = cars.Count == 0 ? null : cars, track };
        await File.WriteAllTextAsync(Path.Combine(folder, "content.json"), JsonSerializer.Serialize(content, json), token);
        string rate = selection.MiBPerSecond == 0 ? "Unlimited upload" : $"{selection.MiBPerSecond} MiB/s per download";
        string summary = $"Sharing {items.Length} ZIP(s)   ·   {LegacyInstanceCatalog.FormatSize(packed)} total   ·   {rate}";
        progress?.Report(new("Downloads", summary, 0.99));
        return summary;
    }

    private async Task WriteZipAsync(string path, CancellationToken token)
    {
        await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        using var zip = new ZipArchive(output, ZipArchiveMode.Create);
        if (_generatedIndex != null)
        {
            var entry = zip.CreateEntry($"content/cars/{Id}/data/proview_nodes.ini", CompressionLevel.Fastest);
            await using var nodes = entry.Open();
            await nodes.WriteAsync(_generatedIndex, token);
        }
        foreach (var file in _files)
        {
            token.ThrowIfCancellationRequested();
            var current = new FileInfo(file.FullName);
            // A subfolder could have been replaced with a junction during host review.
            for (var dir = current.Directory; dir != null && !dir.FullName.Equals(_acRoot, StringComparison.OrdinalIgnoreCase); dir = dir.Parent)
                if (IsLink(dir)) throw new IOException($"{Id} contains a linked directory. Stage the event again.");
            if (IsLink(current) || current.Length != file.Length || current.LastWriteTimeUtc != file.LastWriteTimeUtc)
                throw new IOException($"{Id} changed since review. Stage the event again.");
            var entry = zip.CreateEntry(Path.GetRelativePath(_acRoot, file.FullName).Replace('\\', '/'), CompressionLevel.Fastest);
            await using var input = current.OpenRead();
            await using var destination = entry.Open();
            await input.CopyToAsync(destination, token);
        }
    }
}
