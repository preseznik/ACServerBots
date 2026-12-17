using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using AssettoServer.RaceControl.Core.Content;
using AssettoServer.RaceControl.Core.Models;

namespace AssettoServer.RaceControl.Controls;

public sealed class GridCarPicker : ComboBox
{
    private readonly StackPanel _header = new();
    private readonly TextBox _search = new();
    private readonly TextBlock _empty = new()
    {
        Text = "No matching cars", Margin = new Thickness(8, 2, 8, 8), Visibility = Visibility.Collapsed
    };
    private IReadOnlyList<AcCar>? _cars;

    public GridCarPicker()
    {
        var line = new DockPanel { Margin = new Thickness(8) };
        line.Children.Add(new TextBlock { Text = "Search", Margin = new Thickness(0, 0, 8, 0) });
        line.Children.Add(_search);
        _header.Children.Add(line);
        _header.Children.Add(_empty);
        AutomationProperties.SetName(_search, "Search cars in this row");
        _search.TextChanged += FilterCars;
    }

    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        if (GetTemplateChild("PART_DropDownHeader") is ContentPresenter header)
            header.Content = _header;
    }

    protected override void OnDropDownOpened(EventArgs e)
    {
        base.OnDropDownOpened(e);
        _cars = ItemsSource as IReadOnlyList<AcCar>;
        Dispatcher.InvokeAsync(() =>
        {
            if (IsDropDownOpen) _search.Focus();
        }, DispatcherPriority.Input);
    }

    private void FilterCars(object sender, TextChangedEventArgs e)
    {
        if (_cars is null)
            return;

        // Keep the search field steady as the longest labels disappear.
        _header.MinWidth = _header.ActualWidth;
        // The catalog is shared by every row. Only change this dropdown's list.
        var matches = CarSearch.Filter(_cars, _search.Text);
        SetCurrentValue(ItemsSourceProperty, matches);
        _empty.Visibility = matches.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (!IsDropDownOpen || Keyboard.Modifiers != ModifierKeys.None || e.Key is not (Key.Down or Key.Up or Key.Enter))
        {
            base.OnPreviewKeyDown(e);
            return;
        }

        // Move focus without changing the row's car or skin until the user confirms.
        e.Handled = true;
        int index = Keyboard.FocusedElement is ComboBoxItem item ? ItemContainerGenerator.IndexFromContainer(item) : -1;
        if (e.Key == Key.Enter)
        {
            if (Items.Count > 0)
            {
                if (index >= 0 || !string.IsNullOrWhiteSpace(_search.Text))
                    SetCurrentValue(SelectedIndexProperty, Math.Max(0, index));
                IsDropDownOpen = false;
            }
            return;
        }

        int next = index + (e.Key == Key.Down ? 1 : -1);
        if (index < 0 && e.Key == Key.Down && string.IsNullOrWhiteSpace(_search.Text))
            next = Math.Max(0, SelectedIndex);
        if (next < 0)
            _search.Focus();
        else if (ItemContainerGenerator.ContainerFromIndex(next) is ComboBoxItem result)
            result.Focus();
    }

    protected override void OnDropDownClosed(EventArgs e)
    {
        _cars = null;
        _search.Clear();
        _header.MinWidth = 0;
        _empty.Visibility = Visibility.Collapsed;
        // A filter can hide the selected car. Restore the row's actual choice on dismissal.
        GetBindingExpression(ItemsSourceProperty)?.UpdateTarget();
        GetBindingExpression(SelectedItemProperty)?.UpdateTarget();
        base.OnDropDownClosed(e);
    }
}
