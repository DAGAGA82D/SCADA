using System.Windows;
using System.Windows.Controls;

namespace Scada.Hmi;

public partial class PlantView : UserControl
{
    public PlantView() => InitializeComponent();

    private void OpenStation(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: Panel panel } && int.TryParse(panel.Number, out int station))
            new DetailsWindow(station) { Owner = Window.GetWindow(this) }.Show();
    }
}
