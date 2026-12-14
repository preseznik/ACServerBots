using AssettoServer.Shared.Model;

namespace AssettoServer.RaceControl.ViewModels;

public sealed partial class MainViewModel
{
    public string DownloadStatsDirectory => _paths.DownloadStatsDirectory;

    private LiveDownloads? _downloads;
    public LiveDownloads? Downloads
    {
        get => _downloads;
        private set
        {
            if (!SetProperty(ref _downloads, value)) return;
            OnPropertyChanged(nameof(DownloadSummary));
            OnPropertyChanged(nameof(DownloadRows));
        }
    }

    public string DownloadSummary
    {
        get
        {
            if (Downloads is not { Transfers.Length: > 0 }) return "Waiting for downloads";
            var active = Downloads.Transfers.Where(t => t.State == DownloadState.Sending).ToArray();
            if (active.Length == 0) return "Recent transfers";
            string count = $"{active.Length} active";
            return active.Any(t => t.BytesPerSecond == null) ? count
                : $"{count}   ·   {Size(active.Sum(t => t.BytesPerSecond ?? 0))}/s";
        }
    }

    public IEnumerable<DownloadRow> DownloadRows => Downloads?.Transfers.Select(t => new DownloadRow(
        $"Client {t.Client:00}", t.FileName, t.TotalBytes > 0 ? Math.Floor(100d * t.BytesSent / t.TotalBytes) : 0,
        $"{Size(t.BytesSent)} / {Size(t.TotalBytes)}",
        t.BytesPerSecond is { } rate ? $"{Size(rate)}/s" : t.State.ToString(), t.State)) ?? [];

    private static string Size(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.00} GiB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0.0} MiB",
        >= 1L << 10 => $"{bytes / 1024d:0} KiB",
        _ => $"{bytes} B"
    };

    public sealed record DownloadRow(string Client, string FileName, double Percent, string Progress, string Status, DownloadState State);
}
