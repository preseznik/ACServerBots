using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using AssettoServer.RaceControl.Core.Runtime;
using AssettoServer.RaceControl.ViewModels;

namespace AssettoServer.RaceControl.Controls;

public sealed class LivePanel : HeaderedContentControl
{
    public static readonly DependencyProperty FoldedProperty = DependencyProperty.Register(
        nameof(Folded), typeof(bool), typeof(LivePanel));
    public static readonly DependencyProperty ExpandedProperty = DependencyProperty.Register(
        nameof(Expanded), typeof(bool), typeof(LivePanel));
    public static readonly DependencyProperty ExpandHintProperty = DependencyProperty.Register(
        nameof(ExpandHint), typeof(string), typeof(LivePanel), new PropertyMetadata("Expand"));

    public bool Folded { get => (bool)GetValue(FoldedProperty); set => SetValue(FoldedProperty, value); }
    public bool Expanded { get => (bool)GetValue(ExpandedProperty); set => SetValue(ExpandedProperty, value); }
    public string ExpandHint { get => (string)GetValue(ExpandHintProperty); set => SetValue(ExpandHintProperty, value); }

    internal Point? Position { get; set; }
    internal bool? FoldPreference { get; set; }
}

public partial class LiveTimingPanel : UserControl
{
    public static readonly DependencyProperty CurrentVisibilityProperty = DependencyProperty.Register(
        nameof(CurrentVisibility), typeof(Visibility), typeof(LiveTimingPanel), new PropertyMetadata(Visibility.Collapsed));

    public Visibility CurrentVisibility => (Visibility)GetValue(CurrentVisibilityProperty);
    public static readonly DependencyProperty MapInsetProperty = DependencyProperty.Register(
        nameof(MapInset), typeof(Thickness), typeof(LiveTimingPanel));
    public Thickness MapInset => (Thickness)GetValue(MapInsetProperty);
    private int _front;

    public LiveTimingPanel()
    {
        InitializeComponent();
        IsVisibleChanged += (_, _) => Resize();
        Chat.IsVisibleChanged += (_, _) => Resize();
        Connections.IsVisibleChanged += (_, _) => Resize();
        Tower.IsVisibleChanged += (_, _) => Resize();
    }

    private static LivePanel Owner(object sender) => (LivePanel)((FrameworkElement)sender).TemplatedParent;

    private void Fold_Click(object sender, RoutedEventArgs e)
    {
        var panel = Owner(sender);
        panel.FoldPreference = !panel.Folded;
        Resize();
    }

    private void Expand_Click(object sender, RoutedEventArgs e)
    {
        var panel = Owner(sender);
        panel.Expanded = !panel.Expanded;
        CurrentHeading.Visibility = Tower.Expanded ? Visibility.Visible : Visibility.Collapsed;
        SetValue(CurrentVisibilityProperty, CurrentHeading.Visibility);
        Resize();
    }

    private void Panel_SizeChanged(object sender, SizeChangedEventArgs e) => Resize();
    private void Tower_SizeChanged(object sender, SizeChangedEventArgs e) => Place();

    private void Panel_PreviewMouseDown(object sender, MouseButtonEventArgs e) =>
        Panel.SetZIndex((LivePanel)sender, ++_front);

    private void Resize()
    {
        Tower.Folded = Tower.FoldPreference ?? false;
        Tower.Width = Math.Min(ActualWidth, Tower.Folded ? 172 : Tower.Expanded ? 444 : 362);
        Scroll.MaxHeight = Math.Max(0, Math.Min(ActualHeight - 70, Tower.Expanded ? ActualHeight : 8 * 26));

        // Large maps can dock both logs opposite timing. Respect an explicit choice on smaller maps.
        Chat.Folded = Chat.FoldPreference ?? (ActualWidth < 920 || ActualHeight < 280);
        Connections.Folded = Connections.FoldPreference ?? (ActualWidth < 920 || ActualHeight < 406);
        double room = Math.Max(0, ActualHeight - 10);
        double chatHeight = Chat.Folded ? 36 : Chat.Expanded ? 390 : 216;
        double connectionsHeight = Connections.Folded ? 36 : Connections.Expanded ? 330 : 166;
        if (chatHeight + connectionsHeight > room && Chat.Position == null && Connections.Position == null)
        {
            // Reserve a reachable title bar for each panel even when the map is very short.
            double available = Math.Max(0, room - 72);
            double scale = available / Math.Max(1, chatHeight + connectionsHeight - 72);
            chatHeight = 36 + (chatHeight - 36) * scale;
            connectionsHeight = 36 + (connectionsHeight - 36) * scale;
        }

        Chat.Width = Math.Min(ActualWidth, Chat.Folded ? 148 : Chat.Expanded ? 442 : 336);
        Connections.Width = Math.Min(ActualWidth, Connections.Folded ? 196 : Connections.Expanded ? 442 : 336);
        Chat.Height = Math.Min(ActualHeight, chatHeight);
        Connections.Height = Math.Min(ActualHeight, connectionsHeight);
        Place();
    }

    private void MovePanel(object sender, DragDeltaEventArgs e)
    {
        var panel = Owner(sender);
        panel.Position = new Point(Canvas.GetLeft(panel) + e.HorizontalChange, Canvas.GetTop(panel) + e.VerticalChange);
        Place();
    }

    private void Place()
    {
        double left = 0, right = 0;
        Position(Tower, rightAligned: true);
        Position(Chat);
        Position(Connections, bottom: true);
        // Keep a useful map area on compact windows and release space for folded or floating panels.
        if (left + right + 240 > ActualWidth)
        {
            if (Canvas.GetLeft(Tower) == 0) right = 0;
            else left = 0;
            if (left + right + 180 > ActualWidth) left = right = 0;
        }
        SetValue(MapInsetProperty, new Thickness(left, 0, right, 0));

        void Position(LivePanel panel, bool rightAligned = false, bool bottom = false)
        {
            double maxX = Math.Max(0, ActualWidth - panel.ActualWidth);
            double maxY = Math.Max(0, ActualHeight - panel.ActualHeight);
            double x = Math.Clamp(panel.Position?.X ?? (rightAligned ? maxX : 0), 0, maxX);
            Canvas.SetLeft(panel, x);
            Canvas.SetTop(panel, Math.Clamp(panel.Position?.Y ?? (bottom ? maxY : 0), 0, maxY));
            if (!panel.IsVisible || panel.Folded || maxX == 0) return;
            if (x == 0) left = Math.Max(left, panel.ActualWidth + Margin.Left);
            if (x == maxX) right = Math.Max(right, panel.ActualWidth + Margin.Right);
        }
    }

    private void Log_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (e.ExtentHeightChange == 0) return;
        // Follow incoming lines unless the user has scrolled back to read older messages.
        double previousBottom = e.ExtentHeight - e.ExtentHeightChange - (e.ViewportHeight - e.ViewportHeightChange);
        if (e.VerticalOffset - e.VerticalChange >= previousBottom - 1)
            ((ScrollViewer)sender).ScrollToBottom();
    }

    private void SelectDriver(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: LiveTimingRow row } && DataContext is MainViewModel model)
            model.SelectedLiveCarSessionId = row.SessionId;
        e.Handled = true;
    }
}
