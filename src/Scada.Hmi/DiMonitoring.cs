using System.Globalization;
using System.Net.Http.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Shared;

namespace Scada.Hmi;

public partial class MainWindow
{
    int SelectedStation => 1 + DiStations.Children.Cast<RadioButton>().ToList().FindIndex(b => b.IsChecked == true);

    void ChangeStation(object sender, RoutedEventArgs e)
    {
        if (IsInitialized) ResetChoices();
    }

    void ResetChoices()
    {
        DiChoices.Children.Clear();
        SaveDi.IsEnabled = false;
        DiHint.Text = session?.Role == "Engineer" ? "請確認站別後設定接點。" : "可查看各站設定。僅工程師可儲存變更。";
    }

    async void LoadStation(object sender, RoutedEventArgs e)
    {
        if (busy) return;
        ResetChoices();
        await Execute(async () =>
        {
            int station = SelectedStation;
            using var response = await Request("di/settings");
            if (!response.IsSuccessStatusCode)
            {
                DiHint.Text = "未取得接點設定，請確認服務狀態後再按確定。";
                return;
            }
            var settings = await response.Content.ReadFromJsonAsync<DiSetting[]>();
            var choices = settings?.Where(d => d.Station == station).ToArray();
            if (choices == null || choices.Length == 0)
            {
                DiHint.Text = "查無站別資料，請重新載入。";
                return;
            }
            DiHint.Text = $"目前選取　{model.Contacts[station-1].Name}　　 " +
                (session?.Role == "Engineer" ? "可複選" : "唯讀，僅工程師可儲存變更。");
            foreach (var point in choices)
            {
                DiChoices.Children.Add(new CheckBox
                {
                    Content = $"{point.Tag}　{point.Name}", Tag = point.Tag, IsChecked = point.Enabled,
                    Background = Brushes.White, Foreground = Brushes.White,
                    VerticalContentAlignment = VerticalAlignment.Center, FontSize = 17,
                    Margin = new Thickness(14, 24, 4, 24)
                });
            }
        });
    }

    async void SaveTriggers(object sender, RoutedEventArgs e)
    {
        if (!SaveDi.IsEnabled || session?.Role != "Engineer" || busy) return;
        int station = SelectedStation;
        var selected = DiChoices.Children.Cast<CheckBox>().Where(c => c.IsChecked == true)
            .Select(c => (string)c.Tag).ToArray();
        await Execute(async () =>
        {
            DiHint.Text = "正在儲存…";
            try
            {
                using var response = await Request("di/settings", new DiSelection(station, selected));
                DiHint.Text = response.IsSuccessStatusCode
                    ? $"{model.Contacts[station-1].Name} 已儲存 {selected.Length} 個觸發接點。"
                    : "儲存失敗，請再確認登入權限及接點設定。";
            }
            catch
            {
                DiHint.Text = "結果未知，請重新按確定讀取設定。";
                throw;
            }
        });
    }

    void SetToday()
    {
        StartDate.SelectedDate = EndDate.SelectedDate = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).Date;
        StartTime.Text = "00:00:00";
        EndTime.Text = "23:59:59";
    }

    async void TodayDi(object sender, RoutedEventArgs e)
    {
        if (busy) return;
        SetToday();
        await LoadEvents();
    }

    async void QueryDi(object sender, RoutedEventArgs e) => await LoadEvents();

    static DateTimeOffset? TaiwanTime(DatePicker date, TextBox time)
    {
        if (date.SelectedDate is not DateTime day || day == DateTime.MinValue ||
            !TimeOnly.TryParseExact(time.Text, "HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var clock))
            return null;
        return new DateTimeOffset(DateTime.SpecifyKind(day.Date + clock.ToTimeSpan(), DateTimeKind.Unspecified),
            TimeSpan.FromHours(8));
    }

    async Task LoadEvents()
    {
        if (busy) return;
        DiEvents.ItemsSource = null;
        var from = TaiwanTime(StartDate, StartTime);
        var to = TaiwanTime(EndDate, EndTime);
        if (from == null || to == null || from > to)
        {
            HistoryHint.Text = "請確認起訖日期與時間，時間格式為 HH:mm:ss。";
            return;
        }
        int group = EventGroup.SelectedIndex;
        string name = ((ListBoxItem)EventGroup.SelectedItem).Content.ToString()!;
        string start = Uri.EscapeDataString(from.Value.UtcDateTime.ToString("O"));
        string end = Uri.EscapeDataString(to.Value.UtcDateTime.AddSeconds(1).AddTicks(-1).ToString("O"));
        string filter = group switch
        {
            4 => "&alarmOnly=true",
            >= 1 and <= 3 => $"&station={group}",
            _ => ""
        };
        HistoryHint.Text = "查詢中…";
        await Execute(async () =>
        {
            try
            {
                using var response = await Request($"di/events?from={start}&to={end}{filter}");
                if (!response.IsSuccessStatusCode)
                {
                    HistoryHint.Text = "查詢失敗，請確認起訖範圍及服務狀態。";
                    return;
                }
                var events = await response.Content.ReadFromJsonAsync<DiEvent[]>() ?? [];
                DiEvents.ItemsSource = events.Select(e => new
                {
                    Time = Taiwan(e.Timestamp), Station = model.Contacts[e.Station - 1].Name,
                    e.Tag, e.Name, State = e.Active ? "1　動作" : "0　復歸",
                    Group = e.Alarm ? "DI_Alarm" : "接點紀錄"
                }).ToArray();
                HistoryHint.Text = $"{name}　　{Taiwan(from.Value)} 至 {Taiwan(to.Value)}　　{events.Length} 筆（最新 10,000 筆）";
            }
            catch
            {
                HistoryHint.Text = "無法載入，請確認伺服器連線。";
                throw;
            }
        });
    }
}
