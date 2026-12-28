using System.IO;
using System.Windows;
using System.Windows.Controls;
using AssettoServer.RaceControl.Core.Models;
using AssettoServer.RaceControl.Core.Storage;
using AssettoServer.RaceControl.Theming;

namespace AssettoServer.RaceControl;

public partial class PresetManagerWindow : Window
{
    private readonly PresetStore _store;
    private readonly RaceControlPreset _draft;
    public Guid? SelectedId => (Presets.SelectedItem as PresetSummary)?.Id;

    public PresetManagerWindow(PresetStore store, RaceControlPreset draft, Guid? selectedId)
    {
        InitializeComponent();
        SourceInitialized += (_, _) => ThemeManager.ApplyWindowChrome(this);
        _store = store;
        _draft = draft;
        Refresh(selectedId ?? draft.Id);
    }

    private void Refresh(Guid? id)
    {
        var items = _store.List(_draft.Mode);
        Heading.Text = $"{(_draft.Mode == EventMode.Fps ? "FPS" : "Racing")} presets ({items.Count})";
        Presets.ItemsSource = items;
        Presets.SelectedItem = items.FirstOrDefault(p => p.Id == id) ?? items.FirstOrDefault();
        Actions.IsEnabled = RenameBar.IsEnabled = Presets.SelectedItem != null;
        if (Presets.SelectedItem != null) Presets.ScrollIntoView(Presets.SelectedItem);
    }

    private void SelectionChangedHandler(object sender, SelectionChangedEventArgs e) =>
        NewName.Text = (Presets.SelectedItem as PresetSummary)?.Name ?? "";

    private void Duplicate_Click(object sender, RoutedEventArgs e) => Manage("duplicate");
    private void Rename_Click(object sender, RoutedEventArgs e) => Manage("rename");
    private void Delete_Click(object sender, RoutedEventArgs e) => Manage("delete");

    private void Manage(string action)
    {
        if (Presets.SelectedItem is not PresetSummary item) return;
        if (action == "delete" && MessageBox.Show(this,
                $"Delete saved preset “{item.Name}” and its grid? This cannot be undone.",
                "Delete preset", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No)
            != MessageBoxResult.Yes) return;
        try
        {
            var id = _store.Manage(_draft.Mode, item.Version, action, NewName.Text);
            if (item.Id == _draft.Id && action == "rename" && _draft.Name == item.Name)
                _draft.Name = NewName.Text.Trim();
            Refresh(id);
        }
        catch (Exception error) when (error is PresetError or IOException or UnauthorizedAccessException)
        {
            MessageBox.Show(this, error.Message, Title, MessageBoxButton.OK, MessageBoxImage.Warning);
            Refresh(item.Id);
        }
    }
}
