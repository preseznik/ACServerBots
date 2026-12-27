using System.Windows;
using AssettoServer.RaceControl.Core.Network;
using AssettoServer.RaceControl.Core.Staging;
using static AssettoServer.RaceControl.Core.Staging.LegacyInstanceCatalog;

namespace AssettoServer.RaceControl;

public partial class DownloadReviewWindow : Window
{
    private sealed class Row(EventDownload item)
    {
        public EventDownload Item => item;
        public bool Available => item.Unavailable == null;
        public bool Selected { get; set; }
        public string Size => item.Unavailable ?? FormatSize(item.Bytes);
        public string Detail => $"{(item.IsTrack ? "TRACK" : "CAR")}   ·   {item.Id}"
            + (item.UnpackedPhysics ? "   ·   Unpacked physics" : "")
            + (item.Version != null ? $"   ·   v{item.Version}" : "")
            + (Available ? $"   ·   {item.FileCount:N0} files" : "");
    }

    private sealed record Rate(int Value)
    {
        public string Label => Value == 0 ? "Unlimited" : $"{Value} MiB/s";
    }

    private readonly Row[] _rows;
    private DownloadSelection? _selection;

    public DownloadReviewWindow(IReadOnlyList<EventDownload> items, ServerHosting host)
    {
        InitializeComponent();
        Access.Text = $"{host.Label}   ·   HTTP {host.HttpPort}   ·   " + (host.Locked
            ? "Downloads use the join password. HTTP is unencrypted."
            : "No password. Anyone who can reach the game port can download these files, even without joining.");
        _rows = items.Select(item => new Row(item)).ToArray();
        Options.ItemsSource = _rows;
        Limit.ItemsSource = new[] { 1, 2, 5, 10, 25, 50, 100, 0 }.Select(value => new Rate(value));
        Limit.SelectedIndex = 1;
    }

    public static DownloadSelection? Review(IReadOnlyList<EventDownload> items, ServerHosting host)
    {
        var window = new DownloadReviewWindow(items, host) { Owner = Application.Current.MainWindow };
        return window.ShowDialog() == true ? window._selection : throw new OperationCanceledException();
    }

    private void UpdateSummary(object sender, RoutedEventArgs e)
    {
        if (Limit.SelectedItem is not Rate rate) return;
        var selected = _rows.Where(row => row.Selected && row.Available).Select(row => row.Item).ToArray();
        long bytes = selected.Sum(item => item.Bytes);
        Estimate.Text = selected.Length == 0
            ? _rows.Any(row => row.Available) ? "No files selected." : "No eligible mods in this event."
            : $"{selected.Length} selected   ·   {FormatSize(bytes)} per full set   ·   {FormatSize(bytes * 8)} for 8 full sets"
              + (rate.Value == 0 ? "   ·   Uncapped upload" : $"   ·   ~{Math.Max(1, Math.Ceiling(bytes / (rate.Value * 60d * 1024 * 1024))):N0} min at limit");
        Share.IsEnabled = selected.Length > 0 && Permission.IsChecked == true;
        _selection = Share.IsEnabled ? new DownloadSelection(selected, rate.Value) : null;
    }

    private void Share_Click(object sender, RoutedEventArgs e) => DialogResult = true;

    private void Skip_Click(object sender, RoutedEventArgs e)
    {
        _selection = null;
        DialogResult = true;
    }
}
