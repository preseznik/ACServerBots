using System.IO;
using System.Windows;
using System.Windows.Controls;
using AssettoServer.RaceControl.Core.Runtime;
using AssettoServer.RaceControl.Theming;

namespace AssettoServer.RaceControl;

public partial class DownloadStatisticsWindow : Window
{
    private readonly string _directory;

    public DownloadStatisticsWindow(string directory)
    {
        _directory = directory;
        InitializeComponent();
        SourceInitialized += (_, _) => ThemeManager.ApplyWindowChrome(this);
    }

    private void Period_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded) Refresh_Click(sender, e);
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        Refresh.IsEnabled = Period.IsEnabled = false;
        Warning.Visibility = Visibility.Collapsed;
        int days = Period.SelectedIndex switch { 1 => 1, 2 => 7, 3 => 30, _ => 0 };
        DateTimeOffset? since = days == 0 ? null : DateTimeOffset.UtcNow.AddDays(-days);
        try
        {
            var report = await Task.Run(() => DownloadStatistics.Read(_directory, since));
            DataContext = report;
            Notice.Text = "No downloads recorded for this period.";
            Notice.Visibility = report.Files.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
            if (report.Skipped > 0)
            {
                Warning.Text = $"Skipped {report.Skipped:N0} incomplete or invalid records. Refresh to try again.";
                Warning.Visibility = Visibility.Visible;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            DataContext = null;
            Notice.Text = $"Could not read download statistics. {ex.Message}";
            Notice.Visibility = Visibility.Visible;
        }
        finally
        {
            Refresh.IsEnabled = Period.IsEnabled = true;
        }
    }
}
