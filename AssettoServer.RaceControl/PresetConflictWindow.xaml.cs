using System.Windows;
using AssettoServer.RaceControl.Theming;

namespace AssettoServer.RaceControl;

public partial class PresetConflictWindow : Window
{
    public bool Copy { get; private set; }

    public PresetConflictWindow(string name)
    {
        InitializeComponent();
        SourceInitialized += (_, _) => ThemeManager.ApplyWindowChrome(this);
        Warning.Text = $"“{name}” already exists.";
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        Copy = true;
        DialogResult = true;
    }

    private void Overwrite_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}
