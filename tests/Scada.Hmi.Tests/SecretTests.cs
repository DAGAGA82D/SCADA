using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace Scada.Hmi.Tests;

public sealed class SecretTests
{
    static IEnumerable<FrameworkElement> Elements(DependencyObject parent)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(parent).OfType<FrameworkElement>())
        {
            yield return child;
            foreach (var item in Elements(child)) yield return item;
        }
    }

    [Theory]
    [InlineData("NewPassword")]
    [InlineData("Code")]
    [InlineData("Password")]
    public void OnlyHeldButtonShowsItsOwnSecret(string field) => Sta.Run(() =>
    {
        var value = Guid.NewGuid().ToString("N");
        Window window;
        if (field == "NewPassword")
        {
            var accounts = new AccountsWindow("test");
            accounts.SetIssued(value);
            window = accounts;
        }
        else
        {
            var recovery = new RecoveryWindow(null);
            recovery.ShowOffer(new("test", field == "Code" ? value : "other", field == "Password" ? value : "other"));
            window = recovery;
        }

        var elements = Elements(window).ToArray();
        var button = elements.OfType<Button>().Single(b => b.Name == "Reveal" + field);
        var text = elements.OfType<TextBlock>().Single(b => b.Name == "Issued" + field);
        void Press(RoutedEvent action) => button.RaiseEvent(
            new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = action });
        const string mask = "••••••••••••••••";
        Assert.Equal(mask, text.Text);
        Press(UIElement.PreviewMouseLeftButtonDownEvent);
        Assert.Equal(value, text.Text);
        Assert.DoesNotContain(elements.OfType<TextBlock>(), t => t.Text == "other");
        Press(UIElement.PreviewMouseLeftButtonUpEvent);
        Assert.Equal(mask, text.Text);
        Press(UIElement.PreviewMouseLeftButtonDownEvent);
        button.RaiseEvent(new MouseEventArgs(Mouse.PrimaryDevice, 0) { RoutedEvent = UIElement.MouseLeaveEvent });
        Assert.Equal(mask, text.Text);
        Press(UIElement.PreviewMouseLeftButtonDownEvent);
        window.Close();
        Assert.DoesNotContain(value, text.Text);
        return Task.CompletedTask;
    });
}
