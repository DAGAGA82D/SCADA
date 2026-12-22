using System.IO;
using System.Net.Http.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Microsoft.Win32;
using Shared;

namespace Scada.Hmi;

public class TrendsWindow : Window
{
    readonly ListBox points = new() { Width=232, SelectionMode=SelectionMode.Multiple };
    readonly ComboBox minutes = new() { ItemsSource=new[]{5,15,30,60,240,1440}, SelectedIndex=2, Width=90 };
    readonly StackPanel charts = new();
    readonly TextBlock status = new() {Margin=new Thickness(10), Text="選取 1 至 4 個點位"};
    readonly Button query = new() {Content="查詢", Width=90};
    readonly Button export = new() {Content="匯出 CSV", Width=106, IsEnabled=false};
    readonly CancellationTokenSource stop=new();
    readonly List<string> csv=new();
    Reading[] tags=[];

    public TrendsWindow()
    {
        Title="歷史趨勢　/　台灣時間";
        Width=1100; Height=695; FontSize=15; WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var root=new DockPanel {Margin=new Thickness(12)};
        var tools=new StackPanel {Orientation=Orientation.Horizontal,Margin=new Thickness(0,0,0,12)};
        tools.Children.Add(new TextBlock { Text="最近幾分鐘",Margin=new Thickness(10) });
        foreach(var item in new Control[]{minutes,query,export}) {item.Margin=new Thickness(4); tools.Children.Add(item);}
        tools.Children.Add(status);
        DockPanel.SetDock(tools,Dock.Top);
        root.Children.Add(tools);
        root.Children.Add(points);
        root.Children.Add(new ScrollViewer {Content=charts,VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        Content=root;
        query.Click+=async (_,_)=>await LoadData();
        Loaded+=async (_,_)=>await LoadData();
        Closed+=(_,_)=>stop.Cancel();
        export.Click+=(_,_)=>{
            var dialog=new SaveFileDialog {FileName="history.csv",Filter="CSV|*.csv"};
            if(dialog.ShowDialog(this)!=true)return;
            try { File.WriteAllLines(dialog.FileName,csv,System.Text.Encoding.UTF8); }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException){status.Text="無法寫入檔案";}
        };
    }

    async Task LoadData()
    {
        export.IsEnabled=query.IsEnabled=false;
        charts.Children.Clear();
        csv.Clear();
        csv.Add("TaiwanTime,Tag,Value,Unit,Quality");
        try
        {
            if(tags.Length==0)
            {
                var data=await DetailsWindow.Api.GetFromJsonAsync<Snapshot>("latest",stop.Token);
                tags=data!.Readings;
                foreach(var (r,i) in tags.Select((r,i)=>(r,i)))
                {
                    var item=new ListBoxItem {Content=$"{r.Tag}　{DetailsWindow.Label(i)}",Tag=r,Padding=new Thickness(5)};
                    points.Items.Add(item);
                    item.IsSelected=r.Tag is "LT-101" or "PT-102" or "JT-301";
                }
            }
            var selected=points.SelectedItems.Cast<ListBoxItem>().Select(i=>(Reading)i.Tag).ToArray();
            if(selected.Length is <1 or >4){status.Text="請選取 1 至 4 個點位";return;}
            int duration=(int)minutes.SelectedItem;
            var end=DateTimeOffset.UtcNow;
            status.Text="查詢中…";
            var series = new List<(Reading tag, HistoryPoint[] values)>();
            foreach(var tag in selected)
            {
                var values=await DetailsWindow.Api.GetFromJsonAsync<HistoryPoint[]>(
                    $"history/{tag.Tag}?minutes={duration}&limit=10000",stop.Token) ?? [];
                series.Add((tag,values));
                foreach(var p in values)
                    csv.Add(FormattableString.Invariant($"{p.Timestamp.ToOffset(TimeSpan.FromHours(8)):O},{tag.Tag},{p.Value},{tag.Unit},{p.Quality}"));
            }
            end = DateTimeOffset.UtcNow;
            var start = series.SelectMany(s=>s.values).Select(p=>p.Timestamp).DefaultIfEmpty(end.AddMinutes(-duration)).Min();
            if (end-start < TimeSpan.FromSeconds(1)) start=end.AddMinutes(-duration);
            foreach(var (tag,values) in series) Plot(tag,values,start,end);
            export.IsEnabled=csv.Count>1;
            status.Text=$"{csv.Count-1} 筆　每點最多 10000 筆，空白處無有效資料";
        }
        catch(Exception e) when(e is System.Net.Http.HttpRequestException or OperationCanceledException or System.Text.Json.JsonException)
        {status.Text="查詢失敗，請確認伺服器及歷史資料庫";}
        finally {query.IsEnabled=true;}
    }

    void Plot(Reading tag,HistoryPoint[] data,DateTimeOffset start,DateTimeOffset end)
    {
        var valid=data.Where(p=>p.Quality==Quality.Good && p.Value!=null).Select(p=>p.Value!.Value).ToArray();
        var low=valid.Length==0 ? tag.Min : valid.Min();
        var high=valid.Length==0 ? tag.Max : valid.Max();
        var graph=new Canvas {Width=760,Height=98,Background=Brushes.WhiteSmoke};
        charts.Children.Add(new TextBlock {Margin=new Thickness(12,12,0,5),FontWeight=FontWeights.Bold,
            Text=$"{tag.Tag}　{low:0.###} ～ {high:0.###} {tag.Unit}　　 {data.Length} 筆"});
        charts.Children.Add(new Viewbox {Child=graph,Stretch=Stretch.Uniform,MaxHeight=115});
        charts.Children.Add(new TextBlock {Margin=new Thickness(12,2,0,6),Foreground=Brushes.SlateGray,
            Text=$"{start.ToOffset(TimeSpan.FromHours(8)):MM/dd HH:mm:ss}　→　{end.ToOffset(TimeSpan.FromHours(8)):MM/dd HH:mm:ss}"});
        HistoryPoint? last=null;
        Point previous=default;
        foreach(var p in data)
        {
            if(p.Quality!=Quality.Good || p.Value==null){last=null;continue;}
            var x=756*Math.Clamp((p.Timestamp-start)/(end-start),0,1)+2;
            var y=high==low ? 49 : 92-86*(p.Value.Value-low)/(high-low);
            if(last!=null && (p.Timestamp-last.Timestamp).TotalSeconds<=63)
                graph.Children.Add(new Line {X1=previous.X,Y1=previous.Y,X2=x,Y2=y,Stroke=Brushes.DarkSlateBlue,StrokeThickness=1.6});
            if(data.Length<500 || last==null)
            {
                var dot=new Ellipse {Width=5,Height=5,Fill=Brushes.DarkSlateBlue,ToolTip=$"{p.Timestamp.ToOffset(TimeSpan.FromHours(8)):HH:mm:ss}　{p.Value} {tag.Unit}"};
                Canvas.SetLeft(dot,x-2.5);Canvas.SetTop(dot,y-2.5);graph.Children.Add(dot);
            }
            last=p;previous=new(x,y);
        }
    }
}
