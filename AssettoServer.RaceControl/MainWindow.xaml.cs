using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using AssettoServer.RaceControl.Infrastructure;
using AssettoServer.RaceControl.Core.Models;
using AssettoServer.RaceControl.Core.Storage;
using AssettoServer.RaceControl.Core.Updates;
using AssettoServer.RaceControl.Theming;
using AssettoServer.RaceControl.ViewModels;
using AssettoServer.RaceControl.Web;

namespace AssettoServer.RaceControl;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel = new();
    private bool _initialized;
    private bool _allowClose;
    private bool _closeInProgress;
    private readonly CancellationTokenSource _updateCancellation = new();
    private readonly DispatcherTimer _takeoverInputTimer;
    private bool _leftPressed;
    private bool _rightPressed;
    private bool _throttlePressed;
    private bool _brakePressed;
    private bool _joinDiagnosticPending;
    private string? _lastJoinDiagnosticSnapshot;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _viewModel;
        // Record the picker itself, separately from the value the grid binding commits.
        GridEntries.AddHandler(ComboBox.SelectionChangedEvent, new SelectionChangedEventHandler((_, e) =>
        {
            // Filtering can remove the old selection without choosing a new one.
            if (_viewModel.AdvancedDiagnosticsEnabled && e.AddedItems is [AcCar car]
                && e.OriginalSource is Controls.GridCarPicker { IsDropDownOpen: true, DataContext: GridSlotViewModel row })
                _viewModel.LogCarSelection(car, row.Index);
        }), handledEventsToo: true);
        _viewModel.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.SelectedGridSlot) && _viewModel.SelectedGridSlot is { } slot)
                GridEntries.ScrollIntoView(slot);
            if (e.PropertyName is nameof(MainViewModel.IsFpsMode) or nameof(MainViewModel.SelectedTrack)
                or nameof(MainViewModel.EffectiveGridSummary))
                UpdateCircuit();
            if ((e.PropertyName == nameof(MainViewModel.Preset)
                    || e.PropertyName == nameof(MainViewModel.IsBusy) && !_viewModel.IsBusy)
                && EventCircuit.DataContext is CircuitEntry current)
                current.Report = _viewModel.CreateGridInspector().ReadCached(current.Track);
            if (e.PropertyName is nameof(MainViewModel.Preset) or nameof(MainViewModel.HasJoinInfo)
                or nameof(MainViewModel.SelectedPageIndex))
                QueueJoinDiagnosticSnapshot();
        };
        NetworkBindAddress.SelectionChanged += (_, _) => QueueJoinDiagnosticSnapshot();
        NetworkBindAddress.LostFocus += (_, _) => QueueJoinDiagnosticSnapshot();
        NetworkHttpPort.LostFocus += (_, _) => QueueJoinDiagnosticSnapshot();
        foreach (var button in new[] { NetworkCopyCmLink, LiveCopyCmLink, LiveJoinFromThisPc })
        {
            button.IsVisibleChanged += (_, _) => QueueJoinDiagnosticSnapshot();
            button.IsEnabledChanged += (_, _) => QueueJoinDiagnosticSnapshot();
        }
        RaceControlApp.AttachWebControl(new DispatcherRaceControlWebControl(_viewModel, Dispatcher));
        RaceControlApp.AttachErrorLog(_viewModel.ReportUnexpectedError);
        _viewModel.AttachRegistrations(RaceControlApp.Registrations);
        _takeoverInputTimer = new DispatcherTimer(TimeSpan.FromSeconds(1d / 60d),
            DispatcherPriority.Input, TakeoverInputTimer_Tick, Dispatcher);
        _takeoverInputTimer.Start();
        Closed += (_, _) => { _takeoverInputTimer.Stop(); _updateCancellation.Cancel(); };
    }

    private async void Window_Loaded(object sender, RoutedEventArgs e)
    {
        if (_initialized)
        {
            return;
        }

        _initialized = true;
        UpdateThemeMenuChecks();
        var settings = RaceControlApp.Settings;
        var lastVersion = settings.LastInterfaceVersion;
        if (settings.RecordInterfaceLaunch(AssettoServer.Release.ReleaseIdentity.Version))
            InterfaceOffer.Visibility = Visibility.Visible;
        if (settings.LastInterfaceVersion != lastVersion) RaceControlApp.SaveSettings();
        ApplyDiagnosticSetting(RaceControlApp.Settings.AdvancedDiagnosticLogging);
        await _viewModel.InitializeAsync(RaceControlApp.Settings);
        QueueJoinDiagnosticSnapshot();
        await RaceControlApp.RestartWebDashboardAsync();
        if (AssettoServer.Release.ReleaseIdentity.IsReleaseBuild && RaceControlApp.Settings.CheckForUpdatesOnStartup)
            _ = CheckForUpdatesAtStartupAsync();
    }

    internal bool CanInstallUpdate => !_closeInProgress && !_viewModel.IsBusy && !_viewModel.StopCommand.CanExecute(null);

    private void Updates_Click(object sender, RoutedEventArgs e) => new UpdatesWindow { Owner = this }.ShowDialog();

    private void DownloadStats_Click(object sender, RoutedEventArgs e)
    {
        if (OwnedWindows.OfType<DownloadStatisticsWindow>().FirstOrDefault() is { } open)
        {
            if (open.WindowState == WindowState.Minimized) open.WindowState = WindowState.Normal;
            open.Activate();
            return;
        }
        new DownloadStatisticsWindow(_viewModel.DownloadStatsDirectory) { Owner = this }.Show();
    }

    private async Task CheckForUpdatesAtStartupAsync()
    {
        try
        {
            using var client = ReleaseUpdateService.CreateClient();
            var release = await new ReleaseUpdateService(client).CheckAsync(AssettoServer.Release.ReleaseIdentity.Version,
                RaceControlApp.Settings.IncludePreviewUpdates, _updateCancellation.Token);
            if (release is null || _updateCancellation.IsCancellationRequested || _closeInProgress) return;
            if (MessageBox.Show(this, $"Race Control {release.Version} is available. Open updates?",
                    "Race Control update", MessageBoxButton.YesNo, MessageBoxImage.Information) == MessageBoxResult.Yes)
                new UpdatesWindow(release) { Owner = this }.ShowDialog();
        }
        catch (OperationCanceledException) { }
        catch (Exception exception)
        {
            // Startup remains usable offline and when GitHub is rate limited.
            try
            {
                Directory.CreateDirectory(Path.Combine(RaceControlApp.DataRoot, "Logs"));
                File.AppendAllText(Path.Combine(RaceControlApp.DataRoot, "Logs", "updates.log"),
                    $"[{DateTimeOffset.Now:O}] {exception.Message}{Environment.NewLine}");
            }
            catch (Exception logException) when (logException is IOException or UnauthorizedAccessException) { }
        }
    }

    private void Window_SourceInitialized(object? sender, EventArgs e) => ThemeManager.ApplyWindowChrome(this);

    private async void Window_Closing(object? sender, CancelEventArgs e)
    {
        PersistWindowSettings();
        if (_allowClose)
        {
            _viewModel.Dispose();
            return;
        }

        e.Cancel = true;
        if (_closeInProgress)
            return;
        if (_viewModel.IsServerRunning && RaceControlApp.Settings.ConfirmBeforeStoppingServerOnExit)
        {
            var answer = MessageBox.Show(
                this,
                "The LAN server is still running. Stop it and close Race Control?",
                "AssettoServer Race Control",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question);
            if (answer != MessageBoxResult.Yes)
            {
                return;
            }
        }

        _closeInProgress = true;
        IsEnabled = false;
        try
        {
            if (_viewModel.IsServerRunning)
                await _viewModel.RequestStopAsync();
            await RaceControlApp.StopWebDashboardAsync();
        }
        finally
        {
            // A synchronous stop can finish inside the first WPF Closing event.
            await System.Windows.Threading.Dispatcher.Yield();
            _allowClose = true;
            Close();
        }
    }

    private void RegisteredPlayerPicker_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // The picker is an action, not a stored value: assign, then clear it back to its hint.
        if (sender is not ComboBox { SelectedItem: RegistrationRowViewModel row } picker
            || picker.DataContext is not GridSlotViewModel slot)
            return;
        // Every row shares one list. Only a choice the user made in this picker counts, never a
        // selection change caused by the list being refreshed.
        bool userChoice = picker.IsDropDownOpen || picker.IsKeyboardFocusWithin;
        picker.SelectedItem = null;
        if (userChoice)
            _viewModel.AssignRegistrationToSlot(slot, row);
    }

    private void LogTextBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        LogTextBox.ScrollToEnd();
    }

    private App RaceControlApp => (App)Application.Current;

    private async void NewRace_Click(object sender, RoutedEventArgs e)
    {
        var answer = MessageBox.Show(
            this,
            "Create a new event? Unsaved changes to the current event will be discarded.",
            "New LAN event",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);
        if (answer == MessageBoxResult.Yes)
        {
            await _viewModel.CreateNewEventAsync();
        }
    }

    private async void Settings_Click(object sender, RoutedEventArgs e)
    {
        string previousAcRoot = _viewModel.Preset.AssettoCorsaRoot;
        string previousServerPayload = _viewModel.Preset.ServerPayloadPath;
        var dialog = new SettingsWindow(RaceControlApp.Settings, RaceControlApp.DataRoot,
            previousAcRoot, previousServerPayload, RaceControlApp.WebDashboardStatus) { Owner = this };
        if (dialog.ShowDialog() == true)
        {
            RaceControlApp.ApplySettings(dialog.Settings);
            UpdateThemeMenuChecks();
            ApplyDiagnosticSetting(dialog.Settings.AdvancedDiagnosticLogging);
            await RaceControlApp.RestartWebDashboardAsync();
            if (!string.Equals(previousServerPayload, dialog.ServerPayloadPath,
                    StringComparison.OrdinalIgnoreCase))
                _viewModel.SetServerPayloadPath(dialog.ServerPayloadPath);
            if (!string.Equals(previousAcRoot, dialog.AssettoCorsaRoot,
                    StringComparison.OrdinalIgnoreCase))
                await _viewModel.SetAssettoCorsaRootAsync(dialog.AssettoCorsaRoot);
            else if (dialog.MapsChanged)
                await _viewModel.SetAssettoCorsaRootAsync(dialog.AssettoCorsaRoot);
        }
    }

    private void ApplyDiagnosticSetting(bool enabled)
    {
        if (enabled != _viewModel.AdvancedDiagnosticsEnabled)
            _lastJoinDiagnosticSnapshot = null;
        _viewModel.SetAdvancedDiagnostics(enabled);
        QueueJoinDiagnosticSnapshot();
    }

    private void QueueJoinDiagnosticSnapshot()
    {
        if (!_viewModel.AdvancedDiagnosticsEnabled || _joinDiagnosticPending)
            return;

        _joinDiagnosticPending = true;
        // Let WPF finish applying the selected page, command bindings and visibility trigger.
        Dispatcher.InvokeAsync(() =>
        {
            _joinDiagnosticPending = false;
            if (!_viewModel.AdvancedDiagnosticsEnabled)
                return;

            string page = MainPages.SelectedItem == NetworkPage ? "Network"
                : MainPages.SelectedItem == StatusPage ? "Status" : "Other";
            string snapshot = $"page={page} {_viewModel.DescribeJoinState()} "
                + $"httpPortInputError={Validation.GetHasError(NetworkHttpPort)} "
                + $"livePanel={LiveJoinPanel.Visibility} networkCopy=[{DescribeButton(NetworkCopyCmLink)}] "
                + $"liveCopy=[{DescribeButton(LiveCopyCmLink)}] joinFromThisPc=[{DescribeButton(LiveJoinFromThisPc)}]";
            if (snapshot == _lastJoinDiagnosticSnapshot)
                return;

            _lastJoinDiagnosticSnapshot = snapshot;
            _viewModel.LogDiagnostic($"join-controls {snapshot}");
        }, DispatcherPriority.ContextIdle);
    }

    private static string DescribeButton(Button button)
        => $"visible={button.IsVisible} enabled={button.IsEnabled} "
            + $"commandBound={button.Command is not null} "
            + $"binding={button.GetBindingExpression(Button.CommandProperty)?.Status.ToString() ?? "missing"}";

    private void Interface_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string tag } || !Enum.TryParse<LauncherTheme>(tag, out var theme))
            return;

        var settings = RaceControlApp.Settings.Copy();
        settings.InterfaceTheme = theme;
        RaceControlApp.ApplySettings(settings);
        UpdateThemeMenuChecks();
    }

    private void ThemeMenu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { Tag: string tag } || !Enum.TryParse<AppThemeMode>(tag, out var theme))
        {
            return;
        }

        var settings = RaceControlApp.Settings.Copy();
        settings.Theme = theme;
        RaceControlApp.ApplySettings(settings);
        UpdateThemeMenuChecks();
    }

    private void UpdateThemeMenuChecks()
    {
        InterfaceOffer.Visibility = Visibility.Collapsed;
        foreach (MenuItem item in InterfaceMenu.Items)
            item.IsChecked = (string)item.Tag == RaceControlApp.Settings.InterfaceTheme.ToString();
        UpdateCircuit();
        ThemeSystemMenuItem.IsChecked = RaceControlApp.Settings.Theme == AppThemeMode.System;
        ThemeLightMenuItem.IsChecked = RaceControlApp.Settings.Theme == AppThemeMode.Light;
        ThemeDarkMenuItem.IsChecked = RaceControlApp.Settings.Theme == AppThemeMode.Dark;
    }

    private int RacingCars => _viewModel.Grid.Count(slot => slot.Mode != SlotMode.Spectator);

    private void UpdateCircuit()
    {
        bool modern = !_viewModel.IsFpsMode && RaceControlApp.Settings.InterfaceTheme != LauncherTheme.Legacy;
        CircuitCard.Visibility = modern ? Visibility.Visible : Visibility.Collapsed;
        OriginalSelector.Visibility = OriginalPreview.Visibility = modern ? Visibility.Collapsed : Visibility.Visible;
        LegacySearch.Visibility = _viewModel.IsFpsMode ? Visibility.Collapsed : Visibility.Visible;
        if (!modern || _viewModel.SelectedTrack is not { } track)
            EventCircuit.DataContext = null;
        else if (EventCircuit.DataContext is CircuitEntry current && ReferenceEquals(current.Track, track))
            current.UpdateGridSize(RacingCars);
        else
            EventCircuit.DataContext = new CircuitEntry(track, RacingCars)
            {
                Report = _viewModel.CreateGridInspector().ReadCached(track)
            };
    }

    private void ChooseCircuit_Click(object sender, RoutedEventArgs e)
    {
        if (_viewModel.IsFpsMode) return;
        var settings = RaceControlApp.Settings;
        var inspector = _viewModel.CreateGridInspector();
        var dialog = new CircuitWindow(_viewModel.Tracks, _viewModel.SelectedTrack, RacingCars, settings, inspector) { Owner = this };
        if (dialog.ShowDialog() == true && dialog.Choice is { } choice && !_viewModel.IsFpsMode)
        {
            // A background catalog refresh can replace the instances while the picker is open.
            if (_viewModel.Tracks.FirstOrDefault(t => t.Key.Equals(choice.Key, StringComparison.OrdinalIgnoreCase)) is { } track)
            {
                _viewModel.SelectedTrack = track;
                settings.RememberCircuit(track.Key);
            }
        }
        if (EventCircuit.DataContext is CircuitEntry current)
            current.Report = inspector.ReadCached(current.Track);
        RaceControlApp.SaveSettings();
    }

    private void Documentation_Click(object sender, RoutedEventArgs e)
    {
        var documentation = FindDocumentation();
        if (documentation is null)
        {
            MessageBox.Show(this, "race-control.md was not found beside the app or in the source tree.",
                "Documentation", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        Process.Start(new ProcessStartInfo(documentation) { UseShellExecute = true });
    }

    private async void OpenWebGui_Click(object sender, RoutedEventArgs e)
    {
        if (!RaceControlApp.Settings.WebUiEnabled)
        {
            MessageBox.Show(this, "Enable the Web GUI in Settings first.",
                "Web GUI", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        await RaceControlApp.RestartWebDashboardAsync();
        if (!RaceControlApp.WebDashboardStatus.StartsWith("Listening", StringComparison.Ordinal))
        {
            MessageBox.Show(this, RaceControlApp.WebDashboardStatus,
                "Web GUI", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        string? code = RaceControlApp.IssueWebAdminCode();
        Process.Start(new ProcessStartInfo(RaceControlApp.WebDashboardUrl) { UseShellExecute = true });
        if (code != null)
            MessageBox.Show(this, $"To control the server, enter this one-time code on the Admin page.\n\n{code}\n\nIt expires in two minutes.",
                "Web GUI administrator", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void About_Click(object sender, RoutedEventArgs e)
    {
        MessageBox.Show(
            this,
            "AssettoServer Race Control\n\nNative LAN race and server-authoritative bot event editor.\n\nAGPL-3.0 — modified source and build instructions are included with distributed builds.",
            "About Race Control",
            MessageBoxButton.OK,
            MessageBoxImage.Information);
    }

    private void Exit_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_viewModel.IsBotTakeoverActive)
        {
            if (e.Key == Key.Escape)
            {
                ClearTakeoverKeys();
                _viewModel.ReleaseTakeoverFromInput();
                e.Handled = true;
                return;
            }
            if (SetTakeoverKey(e.Key, true))
            {
                e.Handled = true;
                return;
            }
        }
        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0)
        {
            return;
        }

        if (e.Key == Key.F && MainPages.SelectedIndex == 0 && !_viewModel.IsFpsMode)
        {
            ChooseCircuit_Click(this, new RoutedEventArgs());
            e.Handled = true;
        }
        else if (e.Key == Key.N)
        {
            NewRace_Click(this, new RoutedEventArgs());
            e.Handled = true;
        }
        else if (e.Key == Key.S && _viewModel.SavePresetCommand.CanExecute(null))
        {
            _viewModel.SavePresetCommand.Execute(null);
            e.Handled = true;
        }
        else if (e.Key == Key.OemComma)
        {
            Settings_Click(this, new RoutedEventArgs());
            e.Handled = true;
        }
    }

    private void Window_PreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (_viewModel.IsBotTakeoverActive && SetTakeoverKey(e.Key, false))
            e.Handled = true;
    }

    private void Window_Deactivated(object? sender, EventArgs e) => ClearTakeoverKeys();

    private async void TakeoverInputTimer_Tick(object? sender, EventArgs e)
    {
        if (!_viewModel.IsBotTakeoverActive || !IsActive)
        {
            ClearTakeoverKeys();
            return;
        }
        XInputController.TryRead(out var controller);
        float keyboardSteering = (_rightPressed ? 1 : 0) - (_leftPressed ? 1 : 0);
        float rawSteering = Math.Abs(keyboardSteering) > Math.Abs(controller.Steering)
            ? keyboardSteering
            : controller.Steering;
        // The manual rigid-body input convention is opposite the keyboard/XInput axis.
        // Keep Right and a positive thumb-stick X intuitive at the UI boundary.
        float steering = -rawSteering;
        float throttle = Math.Max(_throttlePressed ? 1 : 0, controller.Throttle);
        float brake = Math.Max(_brakePressed ? 1 : 0, controller.Brake);
        await _viewModel.UpdateTakeoverInputAsync(steering, throttle, brake);
    }

    private bool SetTakeoverKey(Key key, bool pressed)
    {
        switch (key)
        {
            case Key.Left:
                _leftPressed = pressed;
                return true;
            case Key.Right:
                _rightPressed = pressed;
                return true;
            case Key.Up:
                _throttlePressed = pressed;
                return true;
            case Key.Down:
            case Key.Space:
                _brakePressed = pressed;
                return true;
            default:
                return false;
        }
    }

    private void ClearTakeoverKeys()
    {
        _leftPressed = false;
        _rightPressed = false;
        _throttlePressed = false;
        _brakePressed = false;
    }

    private void PersistWindowSettings()
    {
        _viewModel.WritePersistentSettings(RaceControlApp.Settings);
        if (RaceControlApp.Settings.RememberLastPage)
        {
            RaceControlApp.Settings.LastPageIndex = _viewModel.SelectedPageIndex;
        }
        RaceControlApp.SaveSettings();
    }

    private static string? FindDocumentation()
    {
        var bundled = Path.Combine(AppContext.BaseDirectory, "race-control.md");
        if (File.Exists(bundled))
        {
            return bundled;
        }

        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            var candidate = Path.Combine(directory.FullName, "docs", "race-control.md");
            if (File.Exists(candidate))
            {
                return candidate;
            }
            directory = directory.Parent;
        }
        return null;
    }
}
