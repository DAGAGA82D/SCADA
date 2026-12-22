using System.Net.Http.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Shared;

namespace Scada.Hmi;

public partial class MainWindow
{
    static string Taiwan(DateTimeOffset time) => time.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd HH:mm:ss");
    sealed record AlarmRow(AlarmItem Data)
    {
        public string Time => Taiwan(Data.RaisedAt);
        public string Priority => Data.Priority;
        public string Tag => Data.Tag;
        public string Id => Data.Id;
        public string Message => Data.Message;
        public string State => Data.ShelvedUntil is { } end ? $"{Data.State}　擱置至 {Taiwan(end)[5..16]}" : Data.State;
        public string Action => Data.Action;
    }

    async void MonitorAlarms(object sender, RoutedEventArgs e)
    {
        var token = stop.Token;
        using var ticker = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            do
            {
                try
                {
                    var alarms = await api.GetFromJsonAsync<AlarmItem[]>("alarms", token);
                    if (alarms == null) throw new InvalidOperationException();
                    ShowAlarms(alarms);
                }
                catch (Exception ex) when (!token.IsCancellationRequested)
                {
                    System.Diagnostics.Debug.WriteLine(ex.Message);
                    AlarmGrid.ItemsSource = null;
                    AlarmCount.Content = "警報失效";
                    Ticker.Foreground = Brushes.Firebrick;
                    Ticker.Text = "警報來源中斷，請檢查伺服器。";
                }
            } while (await ticker.WaitForNextTickAsync(token));
        }
        catch (Exception) when (token.IsCancellationRequested) { }
    }

    void ShowAlarms(AlarmItem[] alarms)
    {
        var ordered = alarms.OrderBy(a => a.ShelvedUntil != null).ThenBy(a => a.Priority switch { "緊急" => 0, "高" => 1, _ => 2 })
            .ThenByDescending(a => a.RaisedAt).ToArray();
        var pending = ordered.Where(a => a.State != "已確認" && a.ShelvedUntil == null).ToArray();
        AlarmCount.Content = $"未確認　{pending.Length}";
        Ticker.Foreground = pending.FirstOrDefault()?.Priority switch
        {
            "緊急" => Brushes.Firebrick, "高" => Brushes.SaddleBrown, "中" => Brushes.DarkGoldenrod, _ => Brushes.DarkSlateGray
        };
        Ticker.Text = pending.Length == 0 ? "無待確認警報" :
            string.Join("　　 ", pending.Take(3).Select(a => $"▲ {a.Priority}　{a.Tag}　{a.Message}"));
        var rows = ordered.Select(a => new AlarmRow(a)).ToArray();
        if (AlarmGrid.ItemsSource is AlarmRow[] prior && rows.SequenceEqual(prior)) return;
        var id = AlarmGrid.SelectedValue;
        AlarmGrid.ItemsSource = rows;
        AlarmGrid.SelectedValue = id;
    }

    void SelectionChangedAlarm(object sender, SelectionChangedEventArgs e) => UpdateAlarmActions();

    void UpdateAlarmActions()
    {
        var row = AlarmGrid.SelectedItem as AlarmRow;
        Ack.IsEnabled = !busy && CanOperate && row != null && row.Data.State != "已確認";
        Shelve.IsEnabled = !busy && session?.Role == "Supervisor" && row != null && row.Data.ShelvedUntil == null;
    }

    async void AlarmAction(object sender, RoutedEventArgs e)
    {
        if (AlarmGrid.SelectedItem is not AlarmRow row || busy) return;
        bool shelve = ((Button)sender).Tag.ToString() == "shelve";
        int minutes = shelve ? int.Parse((string)((ComboBoxItem)Duration.SelectedItem).Tag) : 0;
        string verb = shelve ? $"擱置 {minutes} 分鐘" : "確認警報";
        if (MessageBox.Show(this,$"{row.Tag}　{row.Message}\n{row.Action}\n\n確定要{verb}？","警報處理",
            MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No) != MessageBoxResult.Yes) return;
        if (row != AlarmGrid.SelectedItem as AlarmRow) { Feedback.Text = "警報已更新，請重新選取。"; return; }
        await Execute(async () =>
        {
            using var response = await Request(shelve ? "alarms/shelve" : "alarms/ack", new AlarmRequest(row.Id,minutes));
            Feedback.Text = response.IsSuccessStatusCode ? $"已處理　{row.Tag}　{verb}" : "請重新確認權限或警報狀態。";
        });
    }
}
