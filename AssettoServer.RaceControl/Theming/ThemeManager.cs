using System.Runtime.Versioning;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using AssettoServer.RaceControl.Core.Storage;

namespace AssettoServer.RaceControl.Theming;

[SupportedOSPlatform("windows")]
public static class ThemeManager
{
    private const string ThemeMarker = "Themes/";
    private const int UseImmersiveDarkMode = 20;
    private const int UseImmersiveDarkModeBefore20H1 = 19;

    public static AppThemeMode AppliedTheme { get; private set; } = AppThemeMode.Dark;

    public static IReadOnlyDictionary<LauncherTheme, string> Themes { get; } = new Dictionary<LauncherTheme, string>
    {
        [LauncherTheme.NightStint] = "Night Stint",
        [LauncherTheme.PitWall] = "Pit Wall",
        [LauncherTheme.Works] = "Works",
        [LauncherTheme.Legacy] = "Legacy"
    };

    public static IReadOnlyDictionary<CircuitView, string> CircuitViews { get; } = new Dictionary<CircuitView, string>
    {
        [CircuitView.ThemeDefault] = "Follow theme",
        [CircuitView.List] = "List and preview",
        [CircuitView.Table] = "Compact table",
        [CircuitView.Tiles] = "Circuit tiles"
    };

    public static void Apply(ApplicationSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var application = Application.Current ?? throw new InvalidOperationException("WPF application is not initialized.");
        var theme = settings.InterfaceTheme;
        bool legacy = theme == LauncherTheme.Legacy, works = theme == LauncherTheme.Works;
        var resolved = legacy ? Resolve(settings.Theme) : works ? AppThemeMode.Light : AppThemeMode.Dark;
        var palette = legacy ? resolved.ToString() : theme.ToString();
        var dictionaries = application.Resources.MergedDictionaries;
        var existing = dictionaries.FirstOrDefault(dictionary =>
            dictionary.Source?.OriginalString.Contains(ThemeMarker, StringComparison.OrdinalIgnoreCase) == true);
        if (existing is not null)
        {
            dictionaries.Remove(existing);
        }

        var brushes = new ResourceDictionary
        {
            Source = new Uri($"Themes/{palette}.xaml", UriKind.Relative),
        };
        dictionaries.Insert(0, brushes);
        var resources = application.Resources;
        resources["GridRowHeight"] = settings.CompactGridRows ? 34d : 42d;
        resources["AccentTextBrush"] = brushes[SystemColors.HighlightTextBrushKey];
        resources["HeadingFont"] = new FontFamily(legacy || works ? "Segoe UI" : "Bahnschrift, Segoe UI");
        resources["CardRadius"] = new CornerRadius(legacy ? 6 : theme == LauncherTheme.PitWall ? 7 : 3);
        resources["CardPadding"] = new Thickness(legacy ? 18 : 15);
        resources["InputPadding"] = legacy ? new Thickness(9, 7, 9, 7) : new Thickness(5, 4, 5, 4);
        resources["NavigationDock"] = legacy || works ? Dock.Left : Dock.Top;
        resources["NavigationWidth"] = legacy ? 194d : works ? 164d : double.NaN;
        resources["NavigationHeight"] = legacy ? 52d : 44d;
        resources["NavigationPadding"] = new Thickness(legacy ? 22 : 14, 0, legacy ? 22 : 14, 0);
        resources["NavigationMarker"] = legacy || works ? new Thickness(3, 0, 0, 0) : new Thickness(0, 0, 0, 3);
        resources["NavigationBrush"] = works ? brushes["ConsoleBrush"] : brushes["ChromeBrush"];
        resources["NavigationTextBrush"] = works ? brushes["ConsoleTextBrush"] : brushes["MutedTextBrush"];
        resources["NavigationHoverBrush"] = works ? new SolidColorBrush(Color.FromRgb(37, 58, 95)) : brushes["HoverBrush"];
        resources["NavigationSelectedBrush"] = works ? brushes["AccentBrush"] : brushes["SelectedBrush"];
        resources["NavigationSelectedTextBrush"] = works ? Brushes.White : brushes["TextBrush"];
        resources["LegacyVisibility"] = legacy ? Visibility.Visible : Visibility.Collapsed;
        resources["ModernVisibility"] = legacy ? Visibility.Collapsed : Visibility.Visible;
        AppliedTheme = resolved;
        foreach (Window window in application.Windows)
        {
            ApplyWindowChrome(window);
        }
    }

    public static void ApplyWindowChrome(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero)
        {
            return;
        }

        var dark = AppliedTheme == AppThemeMode.Dark ? 1 : 0;
        if (DwmSetWindowAttribute(handle, UseImmersiveDarkMode, ref dark, sizeof(int)) != 0)
        {
            _ = DwmSetWindowAttribute(handle, UseImmersiveDarkModeBefore20H1, ref dark, sizeof(int));
        }
    }

    public static AppThemeMode Resolve(AppThemeMode configured)
    {
        if (configured != AppThemeMode.System)
        {
            return configured;
        }

        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("AppsUseLightTheme") is int value && value != 0
            ? AppThemeMode.Light
            : AppThemeMode.Dark;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int valueSize);
}
