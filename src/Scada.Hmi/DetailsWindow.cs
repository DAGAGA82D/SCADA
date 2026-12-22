using System.Net.Http;
using System.Net.Http.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Shared;

namespace Scada.Hmi;

public class DetailsWindow : Window
{
    internal static readonly HttpClient Api = new(new HttpClientHandler {UseProxy=false, AllowAutoRedirect=false})
    {
        BaseAddress = new Uri("http://127.0.0.1:15030/api/"), Timeout = TimeSpan.FromSeconds(2)
    };

    static readonly string[] labels = [
        "汽鼓水位","汽鼓壓力","主蒸汽壓力","主蒸汽溫度","蒸汽流量","給水流量","爐膛壓力","煙氣含氧","燃氣流量","燃氣壓力",
        "水位傳送器 A","水位傳送器 B","水位傳送器 C","燃料跳脫","火焰","送風機","引風機","給水泵 A","給水泵 B",
        "水位設定","主汽壓設定","汽溫設定","含氧設定","首出代碼","水位偏差","冷凝器高壓","模擬倍速",
        "汽機轉速","冷凝器壓力","潤滑油壓","軸承振動","軸承溫度","汽門開度","汽機跳脫","主油泵","備用油泵",
        "有效功率","無效功率","機端電壓","定子電流","頻率","繞組溫度","合閘","發電機保護","負載設定"
    ];
    internal static string Label(int i) => labels.ElementAtOrDefault(i) ?? "";
    readonly CancellationTokenSource stop = new();
    readonly TextBlock header = new() { Foreground=Brushes.White, Background=Brushes.DarkSlateGray, Padding=new Thickness(18), FontSize=19 };
    readonly DataGrid grid = new() { IsReadOnly=true, CanUserSortColumns=false, RowHeight=32, ColumnWidth=new DataGridLength(1,DataGridLengthUnitType.Star),
        HeadersVisibility=DataGridHeadersVisibility.Column, AlternatingRowBackground=Brushes.WhiteSmoke,GridLinesVisibility=DataGridGridLinesVisibility.None };
    public DetailsWindow(int station)
    {
        Title = new[]{"","鍋爐","汽機","電氣"}[station] + "　/　即時點位";
        Width=870; Height=650; FontSize=15; WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var panel = new DockPanel();
        DockPanel.SetDock(header,Dock.Top);
        panel.Children.Add(header);
        panel.Children.Add(grid);
        Content=panel;
        Closed += (_,_) => stop.Cancel();
        Loaded += async (_,_) =>
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            try
            {
                do
                {
                    try
                    {
                        var s = await Api.GetFromJsonAsync<Snapshot>("latest",stop.Token);
                        if (s == null) continue;
                        header.Text = $"PLC 0{station}　{Title}　　 {s.Timestamp.ToOffset(TimeSpan.FromHours(8)):HH:mm:ss}";
                        grid.ItemsSource = s.Readings.Select((r,i)=>new {r,i}).Where(x=>x.r.Station==station).Select(x=>new
                        {
                            點位=x.r.Tag, 名稱=Label(x.i), 讀值=x.r.Quality==Quality.Good ? x.r.Value?.ToString("0.###") : "—",
                            單位=x.r.Unit, 量程=$"{x.r.Min} ～ {x.r.Max}", 品質=QualityText(x.r.Quality)
                        }).ToArray();
                    }
                    catch (Exception e) when(e is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException)
                    {
                        grid.ItemsSource=null;
                        header.Text="通訊失效，等待重新連線";
                    }
                } while(await timer.WaitForNextTickAsync(stop.Token));
            }
            catch(OperationCanceledException) when(stop.IsCancellationRequested) { }
        };
    }
    internal static string QualityText(Quality q) => q switch {Quality.Good=>"正常", Quality.Bad=>"失效", _=>"超量程"};
}
