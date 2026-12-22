using System.Net.Http;
using System.Net.Http.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Shared;

namespace Scada.Hmi;

public sealed class LimitsWindow : Window
{
    readonly HttpClient api = new(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
    {
        BaseAddress = new Uri("http://127.0.0.1:15030/api/"), Timeout = TimeSpan.FromSeconds(3)
    };
    readonly ComboBox points = new() { DisplayMemberPath = "Message", Padding = new Thickness(8) };
    readonly TextBlock detail = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0,14,0,14) };
    readonly TextBox value = new() { Padding = new Thickness(8) };
    readonly Button save = new() { Content = "確認修改", Background = Brushes.LightPink, Padding = new Thickness(16,8,16,8) };
    readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, MinHeight = 48 };

    public LimitsWindow(string token)
    {
        api.DefaultRequestHeaders.Authorization = new("Bearer", token);
        Title = "警報定值　/　工程師";
        Width = 530;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        MonitorStyle.Apply(this);
        FontSize = 15;
        var root = new StackPanel();
        Content = root;
        root.Children.Add(new TextBlock
        {
            Text = "類比警報定值", FontSize = 22, FontWeight = FontWeights.Bold,
            Background = MonitorStyle.Banner(), Foreground = Brushes.White,
            TextAlignment = TextAlignment.Center, Padding = new Thickness(16)
        });
        var panel = new StackPanel();
        root.Children.Add(new Border
        {
            Background = Brushes.WhiteSmoke, Margin = new Thickness(12),
            Padding = new Thickness(16, 4, 16, 16), Child = panel
        });
        panel.Children.Add(new TextBlock { Text = "僅調整 SCADA 警報，PLC 跳機保護維持原設定。", Margin = new Thickness(0,12,0,18) });
        panel.Children.Add(points);
        panel.Children.Add(detail);
        panel.Children.Add(new TextBlock { Text = "新定值", Margin = new Thickness(0,0,0,5) });
        panel.Children.Add(value);
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0,14,0,14) };
        var reset = new Button { Content = "填入預設值", Margin = new Thickness(0,0,12,0), Padding = new Thickness(16,8,16,8) };
        reset.Background = Brushes.LightBlue;
        actions.Children.Add(reset);
        actions.Children.Add(save);
        panel.Children.Add(actions);
        panel.Children.Add(status);
        points.SelectionChanged += (_, _) =>
        {
            if (points.SelectedItem is not LimitSetting s) return;
            detail.Text = $"{s.Key}　　目前 {s.Value} {s.Unit}　　預設 {s.DefaultValue} {s.Unit}\n量程 {s.Min} 至 {s.Max} {s.Unit}　　恢復死區 {(s.Max-s.Min)/100} {s.Unit}";
            value.Text = s.Value.ToString();
            status.Text = "";
        };
        reset.Click += (_, _) => { if (points.SelectedItem is LimitSetting s) value.Text = s.DefaultValue.ToString(); };
        Loaded += async (_, _) => await RefreshLimits();
        Closed += (_, _) => api.Dispose();
        save.Click += async (_, _) =>
        {
            if (points.SelectedItem is not LimitSetting s) return;
            if (!decimal.TryParse(value.Text, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.CurrentCulture, out decimal next) || next < s.Min || next > s.Max)
            {
                status.Text = "請輸入量程內的數字。";
                return;
            }
            if (MessageBox.Show(this, $"{s.Key}　{s.Message}\n{s.Value} → {next} {s.Unit}\n確定套用？",
                "確認警報定值", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes)
                await RefreshLimits(new LimitRequest(s.Key,next));
        };
    }

    async Task RefreshLimits(LimitRequest? edit = null)
    {
        IsEnabled = false;
        try
        {
            if (edit != null)
            {
                using var response = await api.PostAsJsonAsync("limits", edit);
                if (!response.IsSuccessStatusCode)
                {
                    status.Text = response.StatusCode == System.Net.HttpStatusCode.BadRequest ?
                        "定值不符量程或高低限間距，請保留至少 1% 量程的恢復死區。" : "修改失敗，請確認工程師權限。";
                    return;
                }
            }
            var items = await api.GetFromJsonAsync<LimitSetting[]>("limits");
            points.ItemsSource = items;
            points.SelectedItem = items?.FirstOrDefault(s => s.Key == edit?.Key) ?? items?.FirstOrDefault();
            if (edit != null) status.Text = "已更新定值，下一輪採集開始套用。";
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or ObjectDisposedException)
        {
            status.Text = "無法確認設定，請檢查登入及連線後重新開啟。";
        }
        finally { IsEnabled = true; }
    }
}
