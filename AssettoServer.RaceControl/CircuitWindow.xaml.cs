using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using AssettoServer.RaceControl.Core.Content;
using AssettoServer.RaceControl.Core.Models;
using AssettoServer.RaceControl.Core.Staging;
using AssettoServer.RaceControl.Core.Storage;
using AssettoServer.RaceControl.Theming;
using AssettoServer.RaceControl.ViewModels;

namespace AssettoServer.RaceControl;

public partial class CircuitWindow : Window
{
    private readonly CircuitEntry[] _entries;
    private readonly ApplicationSettings _settings;
    private readonly AcTrackLayout? _current;
    private readonly RaceGridInspector _inspector;
    private CancellationTokenSource? _checking;
    public AcTrackLayout? Choice => (Results.SelectedItem as CircuitEntry)?.Track;

    public CircuitWindow(IEnumerable<AcTrackLayout> tracks, AcTrackLayout? current, int gridSize,
        ApplicationSettings settings, RaceGridInspector? inspector = null)
    {
        InitializeComponent();
        _settings = settings;
        _inspector = inspector ?? new RaceGridInspector(new(), settings.AssettoCorsaRoot, settings.ServerPayloadPath);
        _current = current;
        var favorites = settings.FavoriteCircuits.ToHashSet(StringComparer.OrdinalIgnoreCase);
        _entries = tracks.Select(t => new CircuitEntry(t, gridSize, favorites.Contains(t.Key))).ToArray();
        ViewPicker.ItemsSource = ThemeManager.CircuitViews;
        ViewPicker.SelectedValue = settings.CircuitLayout;
        ViewPicker.SelectionChanged += (_, _) => ApplyView();
        Search.TextChanged += (_, _) => Filter();
        Group.SelectionChanged += (_, _) => Filter(Choice);
        AiOnly.Click += (_, _) => Filter(Choice);
        Results.SelectionChanged += (_, _) =>
        {
            CancelGridCheck();
            UpdateSummary();
        };
        Closed += (_, _) => CancelGridCheck();
        Resources["CircuitTileHeight"] = 153d;
        Results.SizeChanged += (_, e) =>
        {
            double height = e.NewSize.Height;
            Resources["CircuitTileHeight"] = Math.Max(122, Math.Floor(height / Math.Max(2, Math.Round(height / 190))) - 11);
        };
        SourceInitialized += (_, _) => ThemeManager.ApplyWindowChrome(this);
        Loaded += async (_, _) =>
        {
            Search.Focus();
            if (Results.SelectedItem is not null) Results.ScrollIntoView(Results.SelectedItem);
            // Read only small, fingerprinted reports. Browsing never starts the server.
            var cached = await Task.Run(() => _entries.Where(e => e.PreflightIssue is null)
                .Select(e => (Entry: e, Report: _inspector.ReadCached(e.Track))).ToArray());
            if (!IsLoaded) return;
            foreach (var item in cached) item.Entry.Report ??= item.Report;
            UpdateSummary();
        };
        ApplyView();
        Filter(current);
    }

    private void ApplyView()
    {
        if (ViewPicker.SelectedValue is not CircuitView layout) return;
        _settings.CircuitLayout = layout;
        if (layout == CircuitView.ThemeDefault)
            layout = _settings.InterfaceTheme switch
            {
                LauncherTheme.Works => CircuitView.Table,
                LauncherTheme.NightStint => CircuitView.Tiles,
                _ => CircuitView.List
            };
        bool tiles = layout == CircuitView.Tiles;
        Results.ItemsPanel = (ItemsPanelTemplate)Resources[tiles ? "Tiles" : "Rows"];
        Results.ItemTemplate = (DataTemplate)Resources[$"{layout}Entry"];
        Results.Tag = tiles;
        PreviewWidth.Width = tiles ? new GridLength(0) : new GridLength(0.76, GridUnitType.Star);
        Columns.Visibility = layout == CircuitView.Table ? Visibility.Visible : Visibility.Collapsed;
        UpdateSummary();
        if (Results.SelectedItem is not null) Results.ScrollIntoView(Results.SelectedItem);
    }

    private void Filter(AcTrackLayout? preferred = null)
    {
        var terms = CircuitSearch.Terms(Search.Text);
        IEnumerable<CircuitEntry> results = _entries.Where(entry =>
            (AiOnly.IsChecked != true || entry.HasLine) && entry.Label.Matches(terms));
        if (Group.SelectedIndex == 0 && terms.Length == 0)
            results = results.OrderByDescending(e => e.Track.Key.Equals(_current?.Key, StringComparison.OrdinalIgnoreCase))
                .ThenByDescending(e => e.Favorite).ThenByDescending(e => e.HasLine);
        if (Group.SelectedIndex == 1) results = results.Where(entry => entry.Favorite);
        if (Group.SelectedIndex == 2)
        {
            var recent = _settings.RecentCircuits;
            results = results.Where(e => recent.Contains(e.Track.Key, StringComparer.OrdinalIgnoreCase))
                .OrderBy(e => recent.FindIndex(key => string.Equals(key, e.Track.Key, StringComparison.OrdinalIgnoreCase)));
        }

        var matches = results.ToArray();
        Results.ItemsSource = matches;
        Results.SelectedItem = matches.FirstOrDefault(e => e.Track.Key.Equals(preferred?.Key, StringComparison.OrdinalIgnoreCase))
                               ?? matches.FirstOrDefault();
        if (Results.SelectedItem is not null) Results.ScrollIntoView(Results.SelectedItem);
        Hint.Visibility = Search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Empty.Visibility = matches.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Empty.Text = _entries.Length == 0 ? "No circuits installed. Refresh installed content on the Event page."
            : "No matching layouts. Try a shorter name or clear the filters.";
        Count.Text = $"{matches.Length} / {_entries.Length}";
        UpdateSummary();
    }

    private void UpdateSummary()
    {
        var entry = Results.SelectedItem as CircuitEntry;
        Use.IsEnabled = entry is not null;
        CheckGrid.IsEnabled = entry is { PreflightIssue: null };
        CheckGrid.Content = _checking is not null ? "Stop check" : entry?.Report is null ? "Check grid" : "Recheck grid";
        CheckState.Text = _checking is null ? entry?.GridStatus ?? "" : "Checking the starting grid…";
        CheckState.SetResourceReference(TextBlock.ForegroundProperty, entry?.GridWarning == true ? "WarningBrush" : "TextBrush");
        bool split = PreviewWidth.Width.IsStar;
        Preview.Visibility = entry is not null && split ? Visibility.Visible : Visibility.Collapsed;
        CapacityWarning.Visibility = !split && entry?.OverCapacity == true ? Visibility.Visible : Visibility.Collapsed;
        Summary.Text = entry is null ? "No layout selected" : split ? entry.Track.Key : $"{entry.Label.Name}   /   {entry.Label.Layout}";
        SummaryStats.Text = entry is null ? "" : split ? "↑ ↓  Browse      Enter  Select      Esc  Cancel"
            : $"{entry.Distance}    ·    {entry.Capacity}    ·    {entry.LineStatus}";
    }

    private void CancelGridCheck()
    {
        _checking?.Cancel();
        _checking = null;
    }

    private async void CheckGrid_Click(object sender, RoutedEventArgs e)
    {
        if (_checking is not null)
        {
            CancelGridCheck();
            UpdateSummary();
            return;
        }
        if (Results.SelectedItem is not CircuitEntry { PreflightIssue: null } entry) return;
        using var check = new CancellationTokenSource();
        _checking = check;
        UpdateSummary();
        string? failure = null;
        try
        {
            var report = await _inspector.CheckAsync(entry.Track, check.Token);
            if (!check.IsCancellationRequested) entry.Report = report;
        }
        catch (OperationCanceledException) when (check.IsCancellationRequested) { }
        catch (OperationCanceledException) { failure = "The server compatibility check timed out."; }
        catch (Exception ex) when (ex is System.IO.IOException or InvalidOperationException
            or System.ComponentModel.Win32Exception or UnauthorizedAccessException or System.IO.InvalidDataException
            or System.Text.Json.JsonException or KeyNotFoundException or ArgumentException)
        {
            failure = ex.Message;
        }
        finally
        {
            if (_checking == check)
            {
                _checking = null;
                UpdateSummary();
                if (failure is not null)
                {
                    CheckState.Text = failure;
                    CheckState.SetResourceReference(TextBlock.ForegroundProperty, "WarningBrush");
                }
            }
        }
    }

    private void Favorite_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton { DataContext: CircuitEntry entry }) return;
        _settings.FavoriteCircuits.RemoveAll(key => string.Equals(key, entry.Track.Key, StringComparison.OrdinalIgnoreCase));
        if (entry.Favorite) _settings.FavoriteCircuits.Add(entry.Track.Key);
        if (Group.SelectedIndex == 1) Filter(Choice);
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        AiOnly.IsChecked = false;
        Group.SelectedIndex = 0;
        Search.Clear();
        Filter(_current);
        Search.Focus();
    }

    private void Window_KeyDown(object sender, KeyEventArgs e)
    {
        if (ViewPicker.IsDropDownOpen || Group.IsDropDownOpen) return;
        if ((e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control)
            || (e.Key == Key.OemQuestion && !Search.IsKeyboardFocused && Keyboard.Modifiers == ModifierKeys.None))
        {
            Search.Focus();
            Search.SelectAll();
        }
        else if (e.Key == Key.Escape && Search.Text.Length != 0)
        {
            Search.Clear();
            Search.Focus();
        }
        else if (Search.IsKeyboardFocused && e.Key is Key.Down or Key.Up && Results.Items.Count > 0)
        {
            Results.SelectedIndex = Math.Clamp(Results.SelectedIndex + (e.Key == Key.Down ? 1 : -1), 0, Results.Items.Count - 1);
            Results.ScrollIntoView(Results.SelectedItem);
        }
        else if (e.Key == Key.Enter && Keyboard.FocusedElement is not ToggleButton
                 && (Search.IsKeyboardFocused || Results.IsKeyboardFocusWithin))
        {
            if (Choice is not null) DialogResult = true;
        }
        else return;
        e.Handled = true;
    }

    private void Results_DoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source
            && ItemsControl.ContainerFromElement(Results, source) is ListBoxItem { IsSelected: true }
            && Keyboard.FocusedElement is not ToggleButton)
            DialogResult = true;
    }

    private void Use_Click(object sender, RoutedEventArgs e)
    {
        if (Choice is not null) DialogResult = true;
    }
}
