using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Shapes;
using Path = System.Windows.Shapes.Path;
using Microsoft.Win32;
using Shared;

namespace Scada.Hmi;

public class TrendsWindow : Window
{
    // 一次最多查詢幾個點位。每點可達一萬筆，設上限以免查詢過久。
    internal const int MaxTags=12;

    // WPF 預設的選取色很淡，且寫死在樣板裡，只設 Background 改不掉，所以換掉整個樣板（控制項的外觀定義）。
    // 觸發條件後者優先：IsSelected 放最後，滑鼠移到已選取的項目上仍是深藍底。
    readonly Style pointStyle = (Style)XamlReader.Parse("""
        <Style TargetType="ListBoxItem" xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation"
               xmlns:x="http://schemas.microsoft.com/winfx/2006/xaml">
          <Setter Property="Template">
            <Setter.Value>
              <ControlTemplate TargetType="ListBoxItem">
                <Border x:Name="back" Background="Transparent" Padding="{TemplateBinding Padding}">
                  <DockPanel>
                    <TextBlock x:Name="check" DockPanel.Dock="Right" Text="✓" Visibility="Hidden"/>
                    <ContentPresenter/>
                  </DockPanel>
                </Border>
                <ControlTemplate.Triggers>
                  <Trigger Property="IsMouseOver" Value="True">
                    <Setter TargetName="back" Property="Background" Value="#A3D5F0"/>
                  </Trigger>
                  <Trigger Property="IsSelected" Value="True">
                    <Setter TargetName="back" Property="Background" Value="#1F4E79"/>
                    <Setter TargetName="check" Property="Visibility" Value="Visible"/>
                    <Setter Property="Foreground" Value="White"/>
                  </Trigger>
                </ControlTemplate.Triggers>
              </ControlTemplate>
            </Setter.Value>
          </Setter>
        </Style>
        """);

    internal readonly ListBox points = new() { Width=232, SelectionMode=SelectionMode.Multiple };
    readonly ComboBox minutes = new() { ItemsSource=new[]{5,15,30,60,240,1440}, SelectedIndex=2, Width=90 };
    internal readonly UniformGrid charts = new() {Columns=1, VerticalAlignment=VerticalAlignment.Top};
    internal readonly TextBlock status = new() {Margin=new Thickness(10), Foreground=Brushes.White, Text=$"選取 1 至 {MaxTags} 個點位"};
    internal readonly Button query = new() {Content="查詢", Width=90, Background=Brushes.LightBlue};
    internal readonly Button export = new() {Content="匯出 CSV", Width=106, IsEnabled=false, Background=Brushes.LightPink};
    readonly CancellationTokenSource stop=new();
    internal List<(Reading tag, HistoryPoint[] values)> series=new();
    Reading[] tags=[];

    readonly string? initialTag;
    public TrendsWindow(string? initialTag = null)
    {
        this.initialTag=initialTag;
        Title="歷史趨勢　/　台灣時間";
        Width=1100; Height=695; FontSize=15; WindowStartupLocation=WindowStartupLocation.CenterOwner;
        MinWidth=820; MinHeight=430;
        MonitorStyle.Apply(this);
        var root=new DockPanel();
        var banner=new TextBlock { Text=Title, Background=MonitorStyle.Banner(), Foreground=Brushes.White,
            Padding=new Thickness(16), FontSize=19, TextAlignment=TextAlignment.Center };
        DockPanel.SetDock(banner,Dock.Top);
        root.Children.Add(banner);
        var tools=new WrapPanel {Margin=new Thickness(4)};
        tools.Children.Add(new TextBlock { Text="最近幾分鐘", Foreground=Brushes.White, Margin=new Thickness(10) });
        foreach(var item in new Control[]{minutes,query,export}) {item.Margin=new Thickness(4); tools.Children.Add(item);}
        tools.Children.Add(status);
        DockPanel.SetDock(tools,Dock.Top);
        root.Children.Add(tools);
        points.ItemContainerStyle=pointStyle;
        points.Margin=new Thickness(12,0,8,12);
        points.Background=new SolidColorBrush(Color.FromRgb(205,239,255));
        root.Children.Add(points);
        root.Children.Add(new ScrollViewer {Content=charts, Background=Brushes.White, Margin=new Thickness(0,0,12,12),
            VerticalScrollBarVisibility=ScrollBarVisibility.Auto});
        Content=root;
        points.SelectionChanged+=SelectionChanged;
        minutes.SelectionChanged+=SelectionChanged;
        query.Click+=async (_,_)=>await LoadData(DetailsWindow.Api);
        Loaded+=async (_,_)=>await LoadData(DetailsWindow.Api);
        Closed+=(_,_)=> { stop.Cancel(); stop.Dispose(); };
        export.Click+=async (_,_)=>{
            var dialog=new SaveFileDialog {FileName="history.csv",Filter="CSV|*.csv"};
            if(dialog.ShowDialog(this)!=true)return;
            await Export(dialog.FileName);
        };
    }

    internal async Task Export(string path)
    {
        if(!export.IsEnabled)return;
        // 匯出期間鎖住查詢與匯出，避免同時寫入兩次，或寫到一半資料被換掉。
        points.IsEnabled=minutes.IsEnabled=export.IsEnabled=query.IsEnabled=false;
        string before=status.Text;
        status.Text="匯出中…";
        var data=series;
        try
        {
            // 組字串和寫檔可能很久，交給背景執行緒，畫面才不會凍結。
            await Task.Run(()=>File.WriteAllLines(path,CsvLines(data),System.Text.Encoding.UTF8));
            status.Text=before;
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException){status.Text="無法寫入檔案";}
        finally {points.IsEnabled=minutes.IsEnabled=export.IsEnabled=query.IsEnabled=true;}
    }

    // yield return 會一次產生一行，不必先把整份 CSV 放進記憶體。
    internal static IEnumerable<string> CsvLines(IEnumerable<(Reading tag, HistoryPoint[] values)> series)
    {
        yield return "TaiwanTime,Tag,Value,Unit,Quality";
        foreach(var (tag,values) in series)
            foreach(var p in values)
                yield return FormattableString.Invariant($"{p.Timestamp.ToOffset(TimeSpan.FromHours(8)):O},{tag.Tag},{p.Value},{tag.Unit},{p.Quality}");
    }

    void SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!query.IsEnabled) return;
        charts.Children.Clear();
        series.Clear();
        export.IsEnabled=false;
        status.Text="選項已變更，請按查詢更新趨勢";
    }

    internal async Task LoadData(HttpClient api)
    {
        var token=stop.Token;
        points.IsEnabled=minutes.IsEnabled=export.IsEnabled=query.IsEnabled=false;
        charts.Children.Clear();
        series=new();
        try
        {
            if(tags.Length==0)
            {
                var data=await api.GetFromJsonAsync<Snapshot>("latest",token);
                if (data == null) { status.Text="找不到點位資料，請稍後重試"; return; }
                tags=data.Readings;
                foreach(var (r,i) in tags.Select((r,i)=>(r,i)))
                {
                    var item=new ListBoxItem {Content=$"{r.Tag}　{DetailsWindow.Label(i)}",Tag=r,Padding=new Thickness(5)};
                    points.Items.Add(item);
                    item.IsSelected=initialTag==null ? r.Tag is "LT-101" or "PT-102" or "JT-301" : r.Tag==initialTag;
                }
                if (points.SelectedItem!=null) points.ScrollIntoView(points.SelectedItem);
            }
            var selected=points.SelectedItems.Cast<ListBoxItem>().Select(i=>(Reading)i.Tag).ToArray();
            if(selected.Length is <1 or >MaxTags){status.Text=$"已選 {selected.Length} 個，請選取 1 至 {MaxTags} 個點位";return;}
            int duration=(int)minutes.SelectedItem;
            var start=DateTimeOffset.UtcNow.AddMinutes(-duration);
            status.Text="查詢中…";
            // 全部讀完才交給圖表與匯出，避免某一點失敗時留下部分查詢結果。
            var result = new List<(Reading tag, HistoryPoint[] values)>();
            foreach(var tag in selected)
            {
                var values=await api.GetFromJsonAsync<HistoryPoint[]>(
                    $"history/{tag.Tag}?minutes={duration}&limit=10000",token) ?? [];
                result.Add((tag,values));
            }
            token.ThrowIfCancellationRequested();
            series=result;
            var end=DateTimeOffset.UtcNow;
            charts.Columns=series.Count>3 ? 2 : 1; // 超過 3 張就排成兩欄，減少捲動
            foreach(var (tag,values) in series) Plot(tag,values,start,end);
            int count=series.Sum(s=>s.values.Length);
            export.IsEnabled=count>0;
            status.Text=$"{count} 筆　每點最多 10000 筆，空白處無有效資料";
        }
        catch(Exception e) when(e is System.Net.Http.HttpRequestException or OperationCanceledException or System.Text.Json.JsonException)
        {status.Text="查詢失敗，請確認伺服器及歷史資料庫";}
        finally {points.IsEnabled=minutes.IsEnabled=query.IsEnabled=true;}
    }

    internal void Plot(Reading tag,HistoryPoint[] data,DateTimeOffset start,DateTimeOffset end)
    {
        var valid=data.Where(p=>p.Quality==Quality.Good && p.Value!=null).Select(p=>p.Value!.Value).ToArray();
        bool binary=tag.Min==0 && tag.Max==1;
        var low=binary || valid.Length==0 ? tag.Min : valid.Min();
        var high=binary || valid.Length==0 ? tag.Max : valid.Max();
        var graph=new Canvas {Width=760,Height=98,Background=Brushes.WhiteSmoke};
        for(int i=0;i<=4;i++)
            graph.Children.Add(new Line {X1=0,X2=760,Y1=6+i*21.5,Y2=6+i*21.5,Stroke=Brushes.Gainsboro});
        var chart=new StackPanel {Margin=new Thickness(0,0,8,0)}; // 標題、曲線、時間範圍合成一格
        charts.Children.Add(chart);
        chart.Children.Add(new TextBlock {Margin=new Thickness(12,12,0,5),FontWeight=FontWeights.Bold,TextWrapping=TextWrapping.Wrap,
            Text=$"{tag.Tag}　{DetailsWindow.Label(Array.IndexOf(tags,tag))}　{low:0.###} ～ {high:0.###} {tag.Unit}　{data.Length} 筆"});
        chart.Children.Add(new Viewbox {Child=graph,Stretch=Stretch.Uniform,MaxHeight=115});
        chart.Children.Add(new TextBlock {Margin=new Thickness(12,2,0,6),Foreground=Brushes.SlateGray,
            Text=$"{start.ToOffset(TimeSpan.FromHours(8)):MM/dd HH:mm:ss}　→　{end.ToOffset(TimeSpan.FromHours(8)):MM/dd HH:mm:ss}"});
        var (line,dots)=BuildLine(data,start,end,low,high,binary);
        // 用斜角接合，尖峰才不會像預設的尖角那樣突出圖框。
        graph.Children.Add(new Path {Data=line,Stroke=Brushes.DarkSlateBlue,StrokeThickness=1.6,StrokeLineJoin=PenLineJoin.Bevel});
        if(data.Length>=ManyPoints)
        {
            graph.Children.Add(new Path {Data=BuildDots(dots),Fill=Brushes.DarkSlateBlue});
            return;
        }
        foreach(var (at,p) in dots)
        {
            var dot=new Ellipse {Width=5,Height=5,Fill=Brushes.DarkSlateBlue,ToolTip=$"{p.Timestamp.ToOffset(TimeSpan.FromHours(8)):HH:mm:ss}　{p.Value} {tag.Unit}"};
            Canvas.SetLeft(dot,at.X-2.5);Canvas.SetTop(dot,at.Y-2.5);graph.Children.Add(dot);
        }
    }

    // 達到這個筆數就只在每段開頭畫點，也不再提供滑鼠提示。
    internal const int ManyPoints=500;

    // 把整條曲線放進一個圖形。若每一筆各建一個 WPF 元件，一萬筆會讓視窗凍結。
    // 相隔超過 63 秒或品質不良就斷線；binary 是 0/1 訊號，畫成階梯。
    // 另外傳回需要畫點的位置：筆數少時是每一筆，筆數多時只有每段開頭，孤立的一筆才看得見。
    internal static (StreamGeometry Line, List<(Point At, HistoryPoint Sample)> Dots) BuildLine(
        HistoryPoint[] data,DateTimeOffset start,DateTimeOffset end,double low,double high,bool binary)
    {
        var line=new StreamGeometry();
        var dots=new List<(Point,HistoryPoint)>();
        using(var pen=line.Open())
        {
            HistoryPoint? last=null;
            Point previous=default;
            foreach(var p in data)
            {
                if(p.Quality!=Quality.Good || p.Value==null){last=null;continue;}
                var x=756*Math.Clamp((p.Timestamp-start)/(end-start),0,1)+2;
                var y=high==low ? 49 : 92-86*(p.Value.Value-low)/(high-low);
                bool newSegment=last==null || (p.Timestamp-last.Timestamp).TotalSeconds>63;
                if(newSegment) pen.BeginFigure(new(x,y),false,false);
                else
                {
                    if(binary) pen.LineTo(new(x,previous.Y),true,false);
                    if(!binary || previous.Y!=y) pen.LineTo(new(x,y),true,false);
                }
                if(data.Length<ManyPoints || newSegment) dots.Add((new(x,y),p));
                last=p;previous=new(x,y);
            }
        }
        line.Freeze(); // 凍結後不再變更，WPF 畫起來較快
        return (line,dots);
    }

    // 所有圓點也合成一個圖形，每個圓由兩段半圓弧組成。
    static StreamGeometry BuildDots(List<(Point At, HistoryPoint Sample)> dots)
    {
        var shape=new StreamGeometry {FillRule=FillRule.Nonzero}; // 圓點重疊時仍填滿
        using(var pen=shape.Open())
            foreach(var (at,_) in dots)
            {
                var left=new Point(at.X-2.5,at.Y);
                var right=new Point(at.X+2.5,at.Y);
                pen.BeginFigure(left,true,true);
                pen.ArcTo(right,new(2.5,2.5),0,false,SweepDirection.Clockwise,false,false);
                pen.ArcTo(left,new(2.5,2.5),0,false,SweepDirection.Clockwise,false,false);
            }
        shape.Freeze();
        return shape;
    }
}
