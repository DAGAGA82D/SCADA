using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace Scada.Hmi.Tests;

public sealed class DatePickerTests
{
    static IEnumerable<CalendarDayButton> Days(DependencyObject parent)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is CalendarDayButton day) yield return day;
            else foreach (var item in Days(child)) yield return item;
        }
    }

    [Fact]
    public void CalendarMouseSelectionChangesStartDateOnly() => Sta.Run(async () =>
    {
        var window = new MainWindow { ShowActivated = false, ShowInTaskbar = false };
        try
        {
            window.DiHistory.Visibility = Visibility.Visible;
            var picker = window.StartDate;
            var original = new DateTime(2024, 2, 28);
            picker.SelectedDate = window.EndDate.SelectedDate = original;
            picker.DisplayDate = original;
            window.Show();
            var button = (Button)picker.Template.FindName("PART_Button", picker);
            button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            var popup = (Popup)picker.Template.FindName("PART_Popup", picker);
            await Sta.Until(() => popup.IsOpen && Days(popup.Child).Any());
            var leapDay = original.AddDays(1);
            var day = Days(popup.Child).Single(b => Equals(b.DataContext, leapDay));
            Assert.True(day.IsEnabled);
            foreach (var action in new[] { Mouse.MouseDownEvent, Mouse.MouseUpEvent })
                day.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = action });
            Assert.Equal(leapDay, picker.SelectedDate);
            Assert.Equal(original, window.EndDate.SelectedDate);
            Assert.False(picker.IsDropDownOpen);
        }
        finally { window.Close(); }
    });
}
