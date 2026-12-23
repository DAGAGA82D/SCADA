using System.Net;
using System.Net.Http.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Scada.Hmi;

internal sealed class RecoveryWindow : Window
{
    // 有登入憑證時只換發復原碼。忘記密碼時，密碼與復原碼須一起更換。
    internal sealed record Offer(string Id, string Code, string? Password);
    readonly string? token;
    readonly StackPanel start = new();
    readonly StackPanel check = new() { Visibility = Visibility.Collapsed, IsEnabled = false };
    readonly TextBlock feedback = new() { Name = "RecoveryFeedback", TextWrapping = TextWrapping.Wrap, MinHeight = 48 };
    readonly PasswordBox input = Field("RecoveryInput");
    readonly PasswordBox code = Field("ConfirmCode");
    readonly PasswordBox password = Field("ConfirmPassword");
    readonly Button confirm = ActionButton("RecoveryConfirm", "確認已保存並啟用");
    Offer? offer;
    bool busy;
    public bool Completed { get; private set; }

    public RecoveryWindow(string? token)
    {
        this.token = token;
        Title = token == null ? "工程師帳號復原" : "建立或換發復原碼";
        Width = 560;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        MonitorStyle.Apply(this);
        FontSize = 15;
        var root = new StackPanel();
        Content = root;
        root.Children.Add(new TextBlock
        {
            Text = Title, FontSize = 22, FontWeight = FontWeights.Bold, TextAlignment = TextAlignment.Center,
            Background = MonitorStyle.Banner(), Foreground = Brushes.White, Padding = new Thickness(16)
        });
        var panel = new StackPanel { Background = Brushes.WhiteSmoke, Margin = new Thickness(12) };
        root.Children.Add(panel);
        foreach (FrameworkElement item in new FrameworkElement[] { start, check, feedback })
        {
            item.Margin = new Thickness(16, 12, 16, 4);
            panel.Children.Add(item);
        }

        start.Children.Add(new TextBlock { Text = token == null ? "已保存的工程師復原碼" : "工程師目前密碼" });
        start.Children.Add(input);
        var prepare = ActionButton("RecoveryPrepare", token == null ? "驗證並產生新密碼及復原碼" : "產生新復原碼");
        start.Children.Add(prepare);
        feedback.Text = token == null
            ? "須先在帳號管理建立復原碼。確認後原密碼與復原碼都會失效，所有工程師登入將登出。"
            : "請離線保存復原碼，與密碼分開保管。確認後先前的復原碼將失效，密碼維持不變。";
        AddSecret("Code", "新復原碼", code, () => offer?.Code);
        if (token == null) AddSecret("Password", "新密碼", password, () => offer?.Password);
        check.Children.Add(confirm);
        prepare.Click += async (_, _) => await Submit(false);
        confirm.Click += async (_, _) => await Submit(true);
        Closing += (_, e) => e.Cancel = busy;
        Closed += (_, _) => Clear();
    }

    static PasswordBox Field(string name) => new()
    {
        Name = name, MaxLength = 256, Padding = new Thickness(6), Margin = new Thickness(0, 6, 0, 12)
    };

    static Button ActionButton(string name, string text) => new()
    {
        Name = name, Content = text, Background = Brushes.LightBlue, Padding = new Thickness(12, 7, 12, 7)
    };

    void AddSecret(string name, string label, PasswordBox field, Func<string?> value)
    {
        var row = new DockPanel { Margin = new Thickness(0, 6, 0, 8) };
        var reveal = ActionButton("Reveal" + name, "按住查看");
        var text = new TextBlock
        {
            Name = "Issued" + name, FontFamily = new FontFamily("Consolas"), FontSize = 17,
            VerticalAlignment = VerticalAlignment.Center
        };
        void Hide() => text.Text = "••••••••••••••••";
        Hide();
        reveal.PreviewMouseLeftButtonDown += (_, _) => text.Text = value();
        reveal.PreviewMouseLeftButtonUp += (_, _) => Hide();
        reveal.LostMouseCapture += (_, _) => Hide();
        reveal.MouseLeave += (_, _) => Hide();
        Deactivated += (_, _) => Hide();
        check.IsVisibleChanged += (_, _) => Hide();
        Closed += (_, _) => Hide();
        DockPanel.SetDock(reveal, Dock.Right);
        row.Children.Add(reveal);
        row.Children.Add(text);
        check.Children.Add(new TextBlock { Text = label, FontWeight = FontWeights.Bold });
        check.Children.Add(row);
        check.Children.Add(new TextBlock { Text = "再次輸入" + label });
        check.Children.Add(field);
    }

    void Clear()
    {
        input.Clear();
        code.Clear();
        password.Clear();
        offer = null;
        check.Visibility = Visibility.Collapsed;
    }

    internal void ShowOffer(Offer next)
    {
        offer = next;
        start.Visibility = Visibility.Collapsed;
        check.Visibility = Visibility.Visible;
        feedback.Text = "請按住查看，分開保存並在 5 分鐘內重新輸入。確認前關閉視窗，原有資料不變。";
    }

    async Task Submit(bool confirming)
    {
        if (busy || Completed) return;
        busy = true;
        start.IsEnabled = check.IsEnabled = false;
        try
        {
            using var api = AccountsWindow.CreateClient(token);
            string step = confirming ? "confirm" : token == null ? "prepare" : "enroll";
            object request = confirming
                ? new { id = offer!.Id, code = code.Password, password = token == null ? password.Password : null }
                : token == null ? new { code = input.Password } : new { password = input.Password };
            input.Clear();
            code.Clear();
            password.Clear();
            using var response = await api.PostAsJsonAsync($"http://127.0.0.1:15030/api/recovery/{step}", request);
            if (response.StatusCode == HttpStatusCode.BadRequest)
            {
                feedback.Text = confirming ? "輸入不符，請重新輸入。" :
                    token == null ? "復原碼無效或尚未建立。" : "請確認目前密碼，連續錯誤請稍後再試。";
                return;
            }
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                feedback.Text = "嘗試次數過多，請稍後再試。";
                return;
            }
            if (response.StatusCode is HttpStatusCode.Conflict or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                Clear();
                start.Visibility = Visibility.Visible;
                feedback.Text = response.StatusCode == HttpStatusCode.Conflict
                    ? "申請已失效，請重新申請。" : "請關閉視窗，重新以工程師身分登入。";
                return;
            }
            response.EnsureSuccessStatusCode();
            if (confirming)
            {
                Clear();
                Completed = true;
                feedback.Text = token == null ? "帳號已復原，請使用新密碼登入。" : "復原碼已生效。";
                return;
            }
            ShowOffer(await response.Content.ReadFromJsonAsync<Offer>() ?? throw new InvalidOperationException());
        }
        catch (Exception)
        {
            // 回應中斷時伺服器可能已提交，保留可查看的內容，避免使用者失去復原資料。
            if (confirming) confirm.IsEnabled = false;
            feedback.Text = !confirming ? "未取得新資料，請檢查連線後重試。" :
                token == null ? "結果未知。請保存新密碼及新復原碼，先試新密碼，失敗再試原復原碼。"
                              : "結果未知。請保留新舊復原碼，連線恢復後重新換發。";
        }
        finally
        {
            busy = false;
            start.IsEnabled = start.Visibility == Visibility.Visible;
            check.IsEnabled = check.Visibility == Visibility.Visible;
        }
    }
}
