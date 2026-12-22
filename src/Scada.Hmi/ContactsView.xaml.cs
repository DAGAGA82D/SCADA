using System.Windows;
using System.Windows.Controls;

namespace Scada.Hmi;

public partial class ContactsView : UserControl
{
    public ContactsView() => InitializeComponent();

    void OpenTrend(object sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: Contact input })
            new TrendsWindow(input.Tag) { Owner = Window.GetWindow(this) }.Show();
    }
}
