using System.Windows;
using System.Windows.Controls;

namespace Scada.Hmi;

public partial class CommunicationsView : UserControl
{
    public CommunicationsView() => InitializeComponent();

    void OpenStation(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: Panel panel } && int.TryParse(panel.Number, out var station))
            new DetailsWindow(station) { Owner = Window.GetWindow(this) }.Show();
    }
}
