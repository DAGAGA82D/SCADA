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
        Name = "TargetAccount", ItemsSource = new[] { "Observer", "Operator", "Supervisor", "Engineer" },
        SelectedIndex = 0, Margin = new Thickness(0, 8, 0, 16), Padding = new Thickness(8)
    };
    readonly TextBlock feedback = new() { TextWrapping = TextWrapping.Wrap, MinHeight = 62 };
    readonly TextBlock secret = new()
    {
        Name = "IssuedNewPassword", FontFamily = new FontFamily("Consolas"), FontSize = 17, VerticalAlignment = VerticalAlignment.Center
    };
    readonly Button reveal = new() { Name = "RevealNewPassword", Content = "按住查看", IsEnabled = false, Background = Brushes.LightBlue };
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
        panel.Children.Add(new TextBlock { Text = "選擇目標帳號。密碼變更或解鎖成功後，該帳號會全部登出。",
            Margin = new Thickness(0, 14, 0, 4), TextWrapping = TextWrapping.Wrap });
        panel.Children.Add(account);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 16) };
        panel.Children.Add(actions);
        var input = new PasswordBox { Name = "ChangePassword", MaxLength = 256, Padding = new Thickness(6) };
        var prompt = new TextBlock { Text = "目前密碼" };
        var change = new Button { Content = "產生新密碼", Padding = new Thickness(12, 6, 12, 6) };
        var cancel = new Button { Content = "取消", Visibility = Visibility.Collapsed, Width = 80 };
        var self = new StackPanel { Visibility = Visibility.Collapsed };
        self.Children.Add(prompt);
        self.Children.Add(input);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 10) };
        buttons.Children.Add(change);
        buttons.Children.Add(cancel);
        self.Children.Add(buttons);
        bool confirming = false;

        void SetStep(bool confirm)
        {
            confirming = confirm;
            input.Clear();
            prompt.Text = confirm ? "再次輸入新密碼" : "目前密碼";
            change.Content = confirm ? "確認變更並登出" : "產生新密碼";
            cancel.Visibility = confirm ? Visibility.Visible : Visibility.Collapsed;
        }

        async Task SendStep(string step)
        {
            if (busy) return;
            busy = true;
            self.IsEnabled = actions.IsEnabled = account.IsEnabled = false;
            HideSecret();
            try
            {
                using var api = CreateClient(token);
                var request = new { Password = step == "cancel" ? "" : input.Password };
                input.Clear();
                using var response = await api.PostAsJsonAsync($"http://127.0.0.1:15030/api/password/{step}", request);
                if (response.StatusCode == HttpStatusCode.BadRequest)
                {
                    feedback.Text = confirming ? "新密碼不符，請重新輸入。" : "請確認目前密碼，連續錯誤請稍後再試。";
                    return;
                }
                if (!response.IsSuccessStatusCode)
                {
                    if (response.StatusCode is not (HttpStatusCode.Conflict or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden))
                        response.EnsureSuccessStatusCode();
                    Clear();
                    SetStep(false);
                    feedback.Text = response.StatusCode == HttpStatusCode.Conflict
                        ? "申請已失效，請重新產生。" : "請重新以工程師身分登入。";
                    return;
                }
                if (step == "prepare")
                {
                    SetIssued(await response.Content.ReadFromJsonAsync<string>());
                    SetStep(true);
                    feedback.Text = "請按住查看並保存新密碼，於 5 分鐘內再次輸入。確認前原密碼仍有效。";
                    return;
                }
                SessionRevoked = step == "confirm";
                Clear();
                SetStep(false);
                feedback.Text = SessionRevoked ? "密碼已變更。請關閉視窗，以新密碼重新登入。" : "已取消，原密碼仍有效。";
            }
            catch (Exception)
            {
                feedback.Text = step == "confirm"
                    ? "結果未知。請保存下方新密碼，關窗後先用新密碼登入，若失敗再試原密碼。"
                    : "無法確認伺服器回應，原密碼未變更。";
                if (step == "confirm") SessionRevoked = true;
            }
            finally
            {
                busy = false;
                self.IsEnabled = !SessionRevoked;
                actions.IsEnabled = account.IsEnabled = !confirming && !SessionRevoked;
            }
        }
        change.Click += async (_, _) => await SendStep(confirming ? "confirm" : "prepare");
        cancel.Click += async (_, _) => await SendStep("cancel");
        panel.Children.Add(self);
        foreach (bool reset in new[] { false, true })
        {
            var button = new Button { Content = reset ? "重設密碼並解鎖" : "僅解除鎖定",
                Background = reset ? Brushes.LightPink : Brushes.LightBlue,
                Padding = new Thickness(16, 8, 16, 8), Margin = new Thickness(0, 0, 10, 0) };
            if (reset) account.SelectionChanged += (_, _) =>
            {
                bool engineer = (string)account.SelectedItem == "Engineer";
                button.Visibility = engineer ? Visibility.Collapsed : Visibility.Visible;
                self.Visibility = engineer ? Visibility.Visible : Visibility.Collapsed;
                input.Clear();
            };
            button.Click += async (_, _) =>
            {
                if (busy) return;
                var name = (string)account.SelectedItem;
                string note = name == "Engineer" ? "你也會登出，請妥善保管登入資料。" : "";
                if (MessageBox.Show(this, $"確定要對 {name} 執行「{button.Content}」？{note}",
                    "確認帳號操作", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No)
                    != MessageBoxResult.Yes) return;
                busy = true;
                input.Clear();
                self.IsEnabled = account.IsEnabled = actions.IsEnabled = false;
                Clear();
                feedback.Text = "等待伺服器確認…";
                try
                {
                    using var api = CreateClient(token);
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
                        SetIssued(await response.Content.ReadFromJsonAsync<string>());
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
                    self.IsEnabled = account.IsEnabled = actions.IsEnabled = !SessionRevoked;
                }
            };
            actions.Children.Add(button);
        }
        var enroll = new Button
        {
            Name = "EnrollRecovery", Content = "建立或換發復原碼", Padding = new Thickness(12, 6, 12, 6),
            Margin = new Thickness(10, 0, 0, 0), Visibility = Visibility.Collapsed
        };
        actions.Children.Add(enroll);
        account.SelectionChanged += (_, _) =>
            enroll.Visibility = (string)account.SelectedItem == "Engineer" ? Visibility.Visible : Visibility.Collapsed;
        enroll.Click += (_, _) =>
        {
            input.Clear();
            Clear();
            new RecoveryWindow(token) { Owner = this }.ShowDialog();
        };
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
        bool allowClose = false;
        Closing += async (_, e) =>
        {
            if (allowClose) return;
            e.Cancel = busy || (confirming && !SessionRevoked);
            if (busy || !e.Cancel) return;
            // 先等取消回應，再讓使用者開下一個視窗，以免取消到同次登入的新申請。
            await SendStep("cancel");
            allowClose = true;
            await Dispatcher.InvokeAsync(Close);
        };
        Closed += (_, _) =>
        {
            Clear();
            input.Clear();
        };
    }

    internal static HttpClient CreateClient(string? token)
    {
        var api = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
            { Timeout = TimeSpan.FromSeconds(5) };
        if (token != null) api.DefaultRequestHeaders.Authorization = new("Bearer", token);
        return api;
    }

    internal void SetIssued(string? value)
    {
        issued = value ?? throw new InvalidOperationException();
        reveal.IsEnabled = true;
        HideSecret();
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
