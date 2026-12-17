#:property TargetFramework=net10.0-windows
#:property UseWPF=true
#:property PublishAot=false
#:project ../AssettoServer.RaceControl/AssettoServer.RaceControl.csproj

using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AssettoServer.RaceControl;
using AssettoServer.RaceControl.Core.Models;
using AssettoServer.RaceControl.ViewModels;

static class GridRestartTest
{
    [STAThread]
    static int Main()
    {
        // Resolve the launcher theme dictionaries in the WPF assembly.
        System.Reflection.Assembly.SetEntryAssembly(typeof(MainWindow).Assembly);
        var marker = Path.Combine(AppContext.BaseDirectory, "portable.json");
        if (!File.Exists(marker))
            File.WriteAllText(marker, "{}");
        var app = new App();
        app.InitializeComponent();
        app.Startup += (_, _) =>
        {
            try
            {
                var window = new MainWindow();
                using var vm = (MainViewModel)window.DataContext;
                var grid = (DataGrid)window.FindName("GridEntries");
                var first = new AcCar("original", "Original", "", "", "", [], "", null,
                    [new("red", "Red", null, null)], true, true, null, null, null, null, null, null);
                var other = first with { Id = "replacement", Name = "Replacement", Skins = [new("blue", "Blue", null, null)] };
                var row = new GridSlotViewModel(new GridSlotPreset { CarId = first.Id }, [first, other], 1);
                vm.Grid.Add(row);
                grid.Measure(new Size(1900, 400));
                grid.Arrange(new Rect(0, 0, 1900, 400));
                grid.UpdateLayout();

                // Restart runs on another tab without ending the DataGrid row edit.
                var pickers = Descendants(grid).OfType<ComboBox>().Where(p => p.DataContext == row).ToList();
                var car = pickers.Single(p => ReferenceEquals(p.ItemsSource, row.Cars));
                car.SelectedItem = other;
                var edited = row.ToPreset();
                if (edited.CarId != other.Id || edited.SkinId != "blue")
                    throw new InvalidOperationException("The selected car or skin did not reach the grid row.");
                var mode = pickers.Single(p => p.SelectedValue is SlotMode);
                mode.SelectedValue = SlotMode.Fixed;
                if (row.ToPreset().Mode != SlotMode.Fixed)
                    throw new InvalidOperationException("The selected mode did not reach the grid row.");
                var team = pickers.Single(p => p.SelectedValue is FpsTeamAssignment);
                team.SelectedValue = FpsTeamAssignment.Team1;
                if (row.ToPreset().FpsTeam != FpsTeamAssignment.Team1)
                    throw new InvalidOperationException("The selected FPS team did not reach the grid row.");
                Console.WriteLine("PASS Grid dropdowns apply changes before Restart reads the row.");
                app.Shutdown(0);
            }
            catch (Exception e)
            {
                Console.Error.WriteLine(e);
                app.Shutdown(1);
            }
        };
        return app.Run();
    }

    static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var nested in Descendants(child))
                yield return nested;
        }
    }
}
