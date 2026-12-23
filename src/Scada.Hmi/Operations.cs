using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Windows;
using System.Windows.Controls;
using Shared;

namespace Scada.Hmi;

public partial class MainWindow
{
    readonly HttpClient api;
    internal LoginResult? session;
    internal DateTimeOffset sessionEnds; // 伺服器的登入期限是 8 小時，本機同步計時
    Snapshot? latest;
    bool busy;
    const string WaitText = "請等待目前的操作完成。";
    bool CanOperate => session?.Role is "Operator" or "Supervisor";
    string TagName => (string)((ComboBoxItem)Target.SelectedItem).Tag;
    bool IsPump => TagName.StartsWith("BFP-");
    static string RoleName(string role) => role switch
    {
        "Supervisor" => "值班主管", "Operator" => "操作員",
        "Engineer" => "工程師", "Observer" => "觀察員", _ => role
    };

    void Page(FrameworkElement page)
    {
        string selected = page == Home ? "home" : page == ValuesPage ? "values" :
            page == Contacts ? "di" : page == Communications ? "comm" :
            page == DiHistory ? "events" : page == DiTriggers ? "triggers" :
            page == AlarmPage ? "alarm" :
            page == AuditPage ? "audit" : page == ControlPage ? "control" : "";
        foreach (Button item in Navigation.Children)
        {
            if (item.Tag.ToString() == selected) item.FontWeight = FontWeights.ExtraBold;
            else item.ClearValue(FontWeightProperty);
        }
        foreach (var view in new FrameworkElement[] { Home, ValuesPage, Contacts, Communications, DiHistory, DiTriggers, Access, AlarmPage, AuditPage, ControlPage })
            view.Visibility = view == page ? Visibility.Visible : Visibility.Collapsed;
        Password.Clear();
        Feedback.Text = "";
        Desired.Clear();
        Pump.SelectedIndex = -1;
        UpdateControls();
    }

    async void Navigate(object sender, RoutedEventArgs e)
    {
        switch (((Button)sender).Tag)
        {
            case "home": Page(Home); break;
            case "values": Page(ValuesPage); break;
            case "di": Page(Contacts); break;
            case "comm": Page(Communications); break;
            case "report": new ReportsWindow { Owner = this }.Show(); break;
            case "events" when !busy:
                Page(DiHistory);
                if (StartDate.SelectedDate == null) SetToday();
                await LoadEvents();
                break;
            case "triggers" when !busy:
                Page(DiTriggers);
                ResetChoices();
                break;
            case "alarm": Page(AlarmPage); break;
            case "control" when CanOperate: Page(ControlPage); break;
            // 切到需要查詢的頁面前，先等目前的操作完成，否則會看到空白頁。
            case "events" or "triggers" or "audit" when busy:
                Feedback.Text = WaitText;
                break;
            case "audit" when AuditButton.IsEnabled:
                Page(AuditPage);
                AuditGrid.ItemsSource = null;
                await Execute(async () =>
                {
                    var sent = session;
                    using var response = await Request("audit");
                    if (!response.IsSuccessStatusCode)
                    {
                        Feedback.Text = "請重新確認稽核權限或登入狀態。";
                        return;
                    }
                    var items = await response.Content.ReadFromJsonAsync<AuditItem[]>();
                    // 等待期間登入可能已失效或換人，舊回應不可再顯示。
                    if (sent == null || session != sent) return;
                    AuditGrid.ItemsSource = items?.Select(a => new
                    {
                        Time = Taiwan(a.Timestamp), a.Username, Role = RoleName(a.Role), a.Action, a.Result
                    });
                });
                break;
            case "limits" when session?.Role == "Engineer" && !busy:
                new LimitsWindow(session.Token) { Owner = this }.ShowDialog();
                break;
            case "accounts" when session?.Role == "Engineer" && !busy:
                var accounts = new AccountsWindow(session.Token) { Owner = this };
                accounts.ShowDialog();
                if (accounts.SessionRevoked)
                {
                    EndSession();
                }
                break;
            case "trend": new TrendsWindow { Owner = this }.Show(); break;
            case string number when int.TryParse(number, out var station):
                new DetailsWindow(station) { Owner = this }.Show();
                break;
        }
    }

    // 每 30 秒執行一次。稽核資料留在畫面上時，登入一失效就要清除。
    internal async Task CheckSession()
    {
        if (session == null) return;
        if (DateTimeOffset.UtcNow >= sessionEnds)
        {
            EndSession();
            return;
        }
        // 伺服器會把被拒絕的查詢寫入稽核，所以只在稽核頁開啟時詢問。
        // 被拒絕一次後登入就清除，不會再問，因此最多多一筆紀錄。
        if (busy || AuditPage.Visibility != Visibility.Visible) return;
        try
        {
            using var response = await Request("audit"); // 若回傳 401，Request 會結束登入
        }
        catch (Exception ex)
        {
            // 暫時連不上不代表登入失效，下次再確認。
            System.Diagnostics.Debug.WriteLine(ex.Message);
        }
    }

    internal async Task<HttpResponseMessage> Request(string endpoint, object? payload = null)
    {
        using var request = new HttpRequestMessage(payload == null ? HttpMethod.Get : HttpMethod.Post, endpoint);
        var sent = session;
        if (sent != null) request.Headers.Authorization = new("Bearer",sent.Token);
        if (payload != null) request.Content = JsonContent.Create(payload);
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        var response = await api.SendAsync(request, deadline.Token);
        // 只結束送出這次請求的登入。等待期間若已重新登入，不可清掉新的登入。
        if (response.StatusCode == HttpStatusCode.Unauthorized && sent != null && session == sent) EndSession();
        return response;
    }

    internal async Task Execute(Func<Task> work, string subject = "")
    {
        if (busy) return;
        busy = true;
        RecoverEngineer.IsEnabled = SignIn.IsEnabled = LoginButton.IsEnabled = false;
        UpdateControls();
        Feedback.Text = "等待伺服器回應…";
        try
        {
            await work();
            if (Feedback.Text is "等待伺服器回應…" or WaitText) Feedback.Text = "";
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine(ex.Message);
            Feedback.Text = subject + "結果未知，請查看回讀值與伺服器連線。未自動重送。";
        }
        finally
        {
            busy = false;
            RecoverEngineer.IsEnabled = SignIn.IsEnabled = LoginButton.IsEnabled = true;
            UpdateControls();
        }
    }

    void EndSession()
    {
        ClearSession();
        Feedback.Text = "登入狀態已失效，請重新登入。";
    }

    void ClearSession()
    {
        session = null;
        AccountsButton.Visibility = Visibility.Collapsed;
        Identity.Text = "訪客　唯讀";
        LoginButton.Content = "登入";
        ControlButton.IsEnabled = AuditButton.IsEnabled = false;
        AuditGrid.ItemsSource = null;
        ResetChoices();
        DiEvents.ItemsSource = null;
        Page(Home);
    }

    async void Account(object sender, RoutedEventArgs e)
    {
        if (session == null)
        {
            Page(Access);
            Username.Focus();
            return;
        }
        await Execute(async () =>
        {
            try
            {
                using var response = await Request("logout", new {});
                Feedback.Text = response.IsSuccessStatusCode ? "已登出" : "本機已登出，伺服器未確認。";
            }
            finally
            {
                string result = Feedback.Text;
                ClearSession();
                Feedback.Text = result;
            }
        });
    }

    void RecoverAccount(object sender, RoutedEventArgs e)
    {
        if (busy || session != null) return;
        Password.Clear();
        var recovery = new RecoveryWindow(null) { Owner = this };
        recovery.ShowDialog();
        if (recovery.Completed) Username.Text = "Engineer";
    }

    async void Login(object sender, RoutedEventArgs e)
    {
        var input = new LoginRequest(Username.Text.Trim(),Password.Password);
        Password.Clear();
        if (input.Username.Length == 0 || input.Password.Length == 0)
        {
            Feedback.Text = "請填寫帳號與密碼。";
            return;
        }
        await Execute(async () =>
        {
            // 從送出前起算，本機只會比伺服器早一點到期，不會較晚。
            var ends = DateTimeOffset.UtcNow.AddHours(8);
            using var response = await Request("login",input);
            if (!response.IsSuccessStatusCode)
            {
                Feedback.Text = "登入失敗，請確認帳號、密碼或稍後再試。";
                return;
            }
            session = await response.Content.ReadFromJsonAsync<LoginResult>() ?? throw new InvalidOperationException();
            sessionEnds = ends;
            Identity.Text = $"{input.Username}　{RoleName(session.Role)}";
            LoginButton.Content = "登出";
            ControlButton.IsEnabled = CanOperate;
            AccountsButton.Visibility = session.Role == "Engineer" ? Visibility.Visible : Visibility.Collapsed;
            AuditButton.IsEnabled = session.Role is "Supervisor" or "Engineer";
            Page(Home);
            if (session.Role == "Engineer")
                Feedback.Text = "尚未建立復原碼？請在帳號管理選擇 Engineer，建立並離線保管復原碼。";
        });
    }

    Reading? Current()
    {
        if (latest == null || !Overview.IsFresh(latest.Timestamp)) return null;
        return latest.Readings.FirstOrDefault(r => r.Tag == TagName && r.Quality == Quality.Good && r.Value.HasValue);
    }

    void UpdateControls()
    {
        if (Target.SelectedIndex < 0) return;
        var r = Current();
        // 等待結果時鎖住表單，避免結果被誤認為是另一個點位的。
        Target.IsEnabled = Desired.IsEnabled = Pump.IsEnabled = !busy;
        SendCommand.IsEnabled = CanOperate && !busy && r != null;
        ConfirmStation.IsEnabled = DiStations.IsEnabled = !busy;
        SaveDi.IsEnabled = DiChoices.IsEnabled = !busy && session?.Role == "Engineer" && DiChoices.Children.Count != 0;
        Readback.Text = r == null ? "回讀失效，無法操作" : IsPump ?
            $"目前狀態　{Format(r.Value!.Value)}" : $"目前設定　{r.Value} {r.Unit}　　　範圍　{r.Min} 至 {r.Max} {r.Unit}";
        UpdateAlarmActions();
    }

    string Format(double value) => IsPump ? value == 1 ? "運轉" : "停止" : value.ToString();

    void TargetChanged(object sender, SelectionChangedEventArgs e)
    {
        Desired.Visibility = IsPump ? Visibility.Collapsed : Visibility.Visible;
        Pump.Visibility = IsPump ? Visibility.Visible : Visibility.Collapsed;
        Desired.Clear();
        Pump.SelectedIndex = -1;
        Feedback.Text = "";
        UpdateControls();
    }

    async void Submit(object sender, RoutedEventArgs e)
    {
        if (!CanOperate || busy || Current() is not { } r) return;
        string? input = IsPump ? (Pump.SelectedItem as ComboBoxItem)?.Tag.ToString() : Desired.Text;
        if (!double.TryParse(input,System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.CurrentCulture,out var value)
            || !double.IsFinite(value))
        {
            Feedback.Text = "請輸入有效數值或選擇泵浦動作。";
            return;
        }
        string note = value < r.Min || value > r.Max ? "超出範圍，送出後將由伺服器拒絕並記錄。" : "確定送出此操作？";
        var question = $"{Target.Text}\n目前　{Format(r.Value!.Value)} {r.Unit}　→　要求　{Format(value)} {r.Unit}\n\n{note}";
        var operatorSession = session;
        if (!ConfirmOperation(question)) return;
        await SendConfirmed(operatorSession, r, value);
    }

    internal async Task SendConfirmed(LoginResult? operatorSession, Reading r, double value)
    {
        // 確認視窗開著時，登入計時器仍會執行。不可沿用另一個登入送出操作。
        if (!CanOperate || session != operatorSession || busy) return;
        if (DateTimeOffset.UtcNow >= sessionEnds) { EndSession(); return; }
        if (Current()?.Value != r.Value)
        {
            Feedback.Text = "目前值已變更或資料失效，請重新核對。";
            return;
        }
        string subject = $"{r.Tag} → {Format(value)}　";
        await Execute(async () =>
        {
            using var response = await Request("commands", new CommandRequest(r.Tag,value));
            if (response.StatusCode == HttpStatusCode.Unauthorized) { Feedback.Text = "登入已失效。"; return; }
            var result = await response.Content.ReadFromJsonAsync<CommandResult>();
            Feedback.Text = subject + (result == null ? "結果未知，請查看回讀。" :
                (result.Accepted ? "成功　" : "未完成　") + result.Message);
        }, subject);
    }

    bool ConfirmOperation(string question)
    {
        var dialog = new Window { Title="確認機組操作", Owner=this, Width=470, SizeToContent=SizeToContent.Height,
            WindowStartupLocation=WindowStartupLocation.CenterOwner, ResizeMode=ResizeMode.NoResize };
        var body = new StackPanel { Margin=new Thickness(24) };
        body.Children.Add(new TextBlock { Text=question, FontSize=17, TextWrapping=TextWrapping.Wrap });
        var buttons = new StackPanel { Orientation=Orientation.Horizontal, HorizontalAlignment=HorizontalAlignment.Right, Margin=new Thickness(0,24,0,0) };
        var cancel = new Button { Content="取消", IsCancel=true, IsDefault=true, Width=100, Height=38 };
        var send = new Button { Content="確認送出", Width=100, Margin=new Thickness(12,0,0,0) };
        System.Windows.Automation.AutomationProperties.SetAutomationId(send, "ConfirmSend");
        send.Click += (_,_) => dialog.DialogResult=true;
        buttons.Children.Add(cancel);
        buttons.Children.Add(send);
        body.Children.Add(buttons);
        dialog.Content=body;
        dialog.Loaded += (_,_) => cancel.Focus();
        return dialog.ShowDialog()==true;
    }
}
