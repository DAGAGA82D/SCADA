using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Scada.Hmi;

public sealed class AccountsWindow : Window
{
    readonly ComboBox account = new()
    {
        ItemsSource = new[] { "Observer", "Operator", "Supervisor", "Engineer" },
        SelectedIndex = 0, Margin = new Thickness(0, 8, 0, 16), Padding = new Thickness(8)
    };
    readonly TextBlock feedback = new() { TextWrapping = TextWrapping.Wrap, MinHeight = 62 };
    readonly TextBlock secret = new()
    {
        FontFamily = new FontFamily("Consolas"), FontSize = 17, VerticalAlignment = VerticalAlignment.Center
    };
    readonly Button reveal = new() { Content = "按住查看", IsEnabled = false, Background = Brushes.LightBlue };
    string? issued;
    bool busy;
    public bool SessionRevoked { get; private set; }

    public AccountsWindow(string token)
    {
        Title = "帳號管理　/　工程師";
        Width = 550;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        MonitorStyle.Apply(this);
        FontSize = 15;
        var root = new StackPanel();
        Content = root;
        root.Children.Add(new TextBlock
        {
            Text = "管理示範帳號", FontSize = 22, FontWeight = FontWeights.Bold,
            Background = MonitorStyle.Banner(), Foreground = Brushes.White,
            TextAlignment = TextAlignment.Center, Padding = new Thickness(16)
        });
        var panel = new StackPanel();
        root.Children.Add(new Border
        {
            Background = Brushes.WhiteSmoke, Margin = new Thickness(12),
            Padding = new Thickness(16, 4, 16, 16), Child = panel
        });
        panel.Children.Add(new TextBlock { Text = "選擇目標帳號。兩種操作都會登出該帳號的所有工作階段。",
            Margin = new Thickness(0, 14, 0, 4), TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(account);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 16) };
        panel.Children.Add(actions);
        foreach (bool reset in new[] { false, true })
        {
            var button = new Button { Content = reset ? "重設密碼並解鎖" : "僅解除鎖定",
                Background = reset ? Brushes.LightPink : Brushes.LightBlue,
                Padding = new Thickness(16, 8, 16, 8), Margin = new Thickness(0, 0, 10, 0) };
            button.Click += async (_, _) =>
            {
                if (busy) return;
                var name = (string)account.SelectedItem;
                string note = name == "Engineer" ? "你也會登出，請妥善保管登入資料。" : "";
                if (MessageBox.Show(this, $"確定要對 {name} 執行「{button.Content}」？{note}",
                    "確認帳號操作", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No)
                    != MessageBoxResult.Yes) return;
                busy = true;
                account.IsEnabled = actions.IsEnabled = false;
                Clear();
                feedback.Text = "等待伺服器確認…";
                try
                {
                    using var api = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
                        { Timeout = TimeSpan.FromSeconds(5) };
                    api.DefaultRequestHeaders.Authorization = new("Bearer", token);
                    string operation = reset ? "reset" : "unlock";
                    using var response = await api.PostAsync($"http://127.0.0.1:15030/api/accounts/{name}/{operation}", null);
                    if (!response.IsSuccessStatusCode)
                    {
                        feedback.Text = response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
                            ? "請重新以工程師身分登入。" : "伺服器無法完成操作。";
                        return;
                    }
                    SessionRevoked = name == "Engineer";
                    if (reset)
                    {
                        issued = await response.Content.ReadFromJsonAsync<string>();
                        reveal.IsEnabled = true;
                        HideSecret();
                        feedback.Text = $"{name} 已重設並解鎖。請私下保存新密碼，關閉視窗或切換帳號後無法再次查看。初始密碼檔不會更新。";
                    }
                    else feedback.Text = $"{name} 已解除鎖定，原密碼仍有效。";
                }
                catch (Exception)
                {
                    feedback.Text = "結果未知，請檢查連線並查閱稽核紀錄。";
                }
                finally
                {
                    busy = false;
                    account.IsEnabled = actions.IsEnabled = !SessionRevoked;
                }
            };
            actions.Children.Add(button);
        }
        panel.Children.Add(feedback);
        var row = new DockPanel { Height = 36 };
        DockPanel.SetDock(reveal, Dock.Right);
        reveal.Width = 105;
        row.Children.Add(reveal);
        row.Children.Add(secret);
        panel.Children.Add(row);
        reveal.PreviewMouseLeftButtonDown += (_, _) => secret.Text = issued;
        reveal.PreviewMouseLeftButtonUp += (_, _) => HideSecret();
        reveal.LostMouseCapture += (_, _) => HideSecret();
        reveal.MouseLeave += (_, _) => HideSecret();
        Deactivated += (_, _) => HideSecret();
        account.SelectionChanged += (_, _) => Clear();
        Closing += (_, e) => e.Cancel = busy;
        Closed += (_, _) => Clear();
    }

    void HideSecret() => secret.Text = issued == null ? "" : "••••••••••••••••";
    void Clear()
    {
        issued = null;
        reveal.IsEnabled = false;
        HideSecret();
        feedback.Text = "";
    }
}
