using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using AssettoServer.RaceControl.Core.Runtime;
using AssettoServer.RaceControl.ViewModels;

namespace AssettoServer.RaceControl.Controls;

public partial class LiveTimingPanel : UserControl
{
    public static readonly DependencyProperty CurrentVisibilityProperty = DependencyProperty.Register(
        nameof(CurrentVisibility), typeof(Visibility), typeof(LiveTimingPanel), new PropertyMetadata(Visibility.Collapsed));

    public Visibility CurrentVisibility => (Visibility)GetValue(CurrentVisibilityProperty);
    public static readonly DependencyProperty MapInsetProperty = DependencyProperty.Register(
        nameof(MapInset), typeof(Thickness), typeof(LiveTimingPanel));
    public Thickness MapInset => (Thickness)GetValue(MapInsetProperty);
    private Point? _position;
    private bool _expanded;
    private bool _folded;

    public LiveTimingPanel()
    {
        InitializeComponent();
        IsVisibleChanged += (_, _) => Place();
    }

    private void Fold_Click(object sender, RoutedEventArgs e)
    {
        _folded = !_folded;
        Fold.Content = _folded ? "\uE70D" : "\uE70E";
        Fold.ToolTip = _folded ? "Show live timing" : "Collapse live timing";
        Body.Visibility = Expand.Visibility = _folded ? Visibility.Collapsed : Visibility.Visible;
        Resize();
    }

    private void Expand_Click(object sender, RoutedEventArgs e)
    {
        _expanded = !_expanded;
        Expand.Content = _expanded ? "\uE73F" : "\uE740";
        Expand.ToolTip = _expanded ? "Compact view" : "Expand with current lap times";
        CurrentHeading.Visibility = _expanded ? Visibility.Visible : Visibility.Collapsed;
        SetValue(CurrentVisibilityProperty, CurrentHeading.Visibility);
        Resize();
    }

    private void Panel_SizeChanged(object sender, SizeChangedEventArgs e) => Resize();
    private void Tower_SizeChanged(object sender, SizeChangedEventArgs e) => Place();

    private void Resize()
    {
        Tower.Width = Math.Min(ActualWidth, _folded ? 172 : _expanded ? 444 : 362);
        Scroll.MaxHeight = Math.Max(0, Math.Min(ActualHeight - 70, _expanded ? ActualHeight : 8 * 26));
        Place();
    }

    private void MovePanel(object sender, DragDeltaEventArgs e)
    {
        _position = new Point(Canvas.GetLeft(Tower) + e.HorizontalChange, Canvas.GetTop(Tower) + e.VerticalChange);
        Place();
    }

    private void Place()
    {
        double maxX = Math.Max(0, ActualWidth - Tower.ActualWidth);
        double maxY = Math.Max(0, ActualHeight - Tower.ActualHeight);
        double x = Math.Clamp(_position?.X ?? maxX, 0, maxX);
        Canvas.SetLeft(Tower, x);
        Canvas.SetTop(Tower, Math.Clamp(_position?.Y ?? 0, 0, maxY));

        // Fit the map beside a docked table. Floating it or folding it frees the whole viewport.
        double inset = IsVisible && !_folded && maxX > 0 ? Tower.ActualWidth + Margin.Right : 0;
        SetValue(MapInsetProperty, new Thickness(x == 0 ? inset : 0, 0, x == maxX ? inset : 0, 0));
    }

    private void SelectDriver(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: LiveTimingRow row } && DataContext is MainViewModel model)
            model.SelectedLiveCarSessionId = row.SessionId;
        e.Handled = true;
    }
}
