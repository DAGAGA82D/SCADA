using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using Shared;

namespace Scada.Hmi.Tests;

public sealed class TrendsTests
{
    static readonly DateTimeOffset start = new(2026, 12, 23, 0, 0, 0, TimeSpan.Zero);
    static readonly Reading level = new("LT-101", 1, 0, "mm", Quality.Good, -400, 400);
    static HistoryPoint At(double seconds, double? value, Quality quality = Quality.Good) =>
        new(start.AddSeconds(seconds), value, quality);
    static HistoryPoint[] Wave(int count) =>
        Enumerable.Range(0, count).Select(i => At(i, 100 * Math.Sin(i / 300.0) + i % 7)).ToArray();
    static Canvas Graph(TrendsWindow window) => (Canvas)((Viewbox)((StackPanel)window.charts.Children[0]).Children[1]).Child;

    sealed class HistoryServer : HttpMessageHandler
    {
        public readonly TaskCompletionSource SecondQuery = new();
        public readonly TaskCompletionSource Continue = new();
        public int Requests;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Requests++;
            if (request.RequestUri!.AbsolutePath.EndsWith("/latest"))
                return new(HttpStatusCode.OK) { Content = JsonContent.Create(new Snapshot(DateTimeOffset.UtcNow,
                    [level, level with { Tag = "PT-102" }])) };
            if (Requests == 3)
            {
                SecondQuery.SetResult();
                await Continue.Task.WaitAsync(token);
                return new(HttpStatusCode.ServiceUnavailable);
            }
            return new(HttpStatusCode.OK) { Content = JsonContent.Create(new HistoryPoint[] {
                new(DateTimeOffset.UtcNow.AddMinutes(-2), 5, Quality.Good) }) };
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PartialHistoryIsNeverExportedAndClosingCancelsQuery(bool close) => Sta.Run(async () =>
    {
        var server = new HistoryServer();
        using var api = new HttpClient(server) { BaseAddress = new Uri("http://127.0.0.1/api/") };
        var window = new TrendsWindow();
        var task = window.LoadData(api);
        await server.SecondQuery.Task.WaitAsync(TimeSpan.FromSeconds(5));
        if (close) window.Close();
        else server.Continue.SetResult();
        await task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(window.series);
        Assert.Empty(window.charts.Children);
        Assert.False(window.export.IsEnabled);
        if (close) return;
        Assert.StartsWith("查詢失敗", window.status.Text);
        Assert.True(window.query.IsEnabled);
        await window.LoadData(api);
        Assert.Equal(2, window.series.Count);
        Assert.True(window.export.IsEnabled);
        // 最近 30 分鐘只有兩分鐘前的資料，左側缺資料的時段應留白。
        var dot = Assert.Single(Graph(window).Children.OfType<Ellipse>());
        Assert.InRange(Canvas.GetLeft(dot), 690, 720);
        window.Close();
    });

    // 固定回傳 13 個點位，每個點位各一筆歷史資料。
    sealed class ManyTagsServer : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = request.RequestUri!.AbsolutePath.EndsWith("/latest")
                    ? JsonContent.Create(new Snapshot(DateTimeOffset.UtcNow,
                        [.. Enumerable.Range(0, 13).Select(i => level with { Tag = $"T-{i}" })]))
                    : JsonContent.Create(new HistoryPoint[] { new(DateTimeOffset.UtcNow, 5, Quality.Good) })
            });
    }

    [Theory]
    [InlineData(3, 3, 1)]
    [InlineData(5, 5, 2)]
    [InlineData(12, 12, 2)]
    [InlineData(13, 0, 1)] // 超過上限時不查詢
    public void UpToTwelveTagsCanBePlotted(int selected, int plotted, int columns) => Sta.Run(async () =>
    {
        using var api = new HttpClient(new ManyTagsServer()) { BaseAddress = new Uri("http://127.0.0.1/api/") };
        var window = new TrendsWindow("T-0");
        await window.LoadData(api);
        foreach (var item in window.points.Items.Cast<ListBoxItem>().Take(selected)) item.IsSelected = true;
        await window.LoadData(api);
        Assert.Equal(plotted, window.charts.Children.Count);
        Assert.Equal(plotted, window.series.Count);
        Assert.Equal(columns, window.charts.Columns);
        Assert.Equal(plotted > 0, window.export.IsEnabled);
        if (plotted == 0) Assert.Equal("已選 13 個，請選取 1 至 12 個點位", window.status.Text);
        window.Close();
    });

    [Fact]
    public void SelectedTagIsClearlyHighlighted() => Sta.Run(async () =>
    {
        using var api = new HttpClient(new ManyTagsServer()) { BaseAddress = new Uri("http://127.0.0.1/api/") };
        var window = new TrendsWindow("T-0");
        await window.LoadData(api);
        var content = (FrameworkElement)window.Content;
        content.Measure(new Size(1100, 695));
        content.Arrange(new Rect(0, 0, 1100, 695));
        content.UpdateLayout();
        var on = (ListBoxItem)window.points.Items[0];
        var off = (ListBoxItem)window.points.Items[1];
        static Color Back(ListBoxItem item) => ((SolidColorBrush)((Border)item.Template.FindName("back", item)).Background).Color;
        static Visibility Check(ListBoxItem item) => ((TextBlock)item.Template.FindName("check", item)).Visibility;
        Assert.Equal(Color.FromRgb(0x1F, 0x4E, 0x79), Back(on));
        Assert.Equal(Colors.White, ((SolidColorBrush)on.Foreground).Color);
        Assert.Equal(Visibility.Visible, Check(on));
        Assert.Equal(Colors.Transparent, Back(off));
        Assert.Equal(Visibility.Hidden, Check(off));
        window.Close();
    });

    [Fact]
    public void LargeQueryUsesFewElements() => Sta.Run(() =>
    {
        var window = new TrendsWindow();
        window.Plot(level, Wave(10000), start, start.AddSeconds(10000));
        Assert.InRange(Graph(window).Children.Count, 6, 10); // 5 條格線加上曲線
        return Task.CompletedTask;
    });

    // 把圖形拆成「每段的所有頂點」，方便比對。
    static Point[][] Figures(HistoryPoint[] data, bool binary = false, double seconds = 756)
    {
        var (line, _) = TrendsWindow.BuildLine(data, start, start.AddSeconds(seconds), 0, 1, binary);
        return PathGeometry.CreateFromGeometry(line).Figures.Select(f => f.Segments
            .SelectMany(s => s is PolyLineSegment many ? many.Points.ToArray() : [((LineSegment)s).Point])
            .Prepend(f.StartPoint).ToArray()).ToArray();
    }

    [Fact]
    public void GapOver63SecondsBreaksLine()
    {
        var figures = Figures([At(0, 0), At(63, 1), At(126.1, 0), At(127, 1)]);
        Assert.Equal(2, figures.Length);
        Assert.Equal([new(2, 92), new(65, 6)], figures[0]);
    }

    [Theory]
    [InlineData(5.0, Quality.Bad)]
    [InlineData(5.0, Quality.OutOfRange)]
    [InlineData(null, Quality.Good)]
    public void InvalidSampleBreaksLine(double? value, Quality quality)
    {
        var figures = Figures([At(0, 0), At(1, 1), At(2, value, quality), At(3, 1), At(4, 0)]);
        Assert.Equal(2, figures.Length);
        Assert.All(figures, f => Assert.Equal(2, f.Length));
    }

    [Fact]
    public void BinaryTagIsDrawnAsSteps() =>
        Assert.Equal([new(2, 92), new(12, 92), new(12, 6), new(22, 6)],
            Assert.Single(Figures([At(0, 0), At(10, 1), At(20, 1)], binary: true)));

    [Fact]
    public void ManyPointsMarkOnlySegmentStartsSoIsolatedPointStaysVisible()
    {
        HistoryPoint[] data = [.. Wave(600), At(700, 5), At(800, 5)];
        var (_, dots) = TrendsWindow.BuildLine(data, start, start.AddSeconds(800), -200, 200, false);
        Assert.Equal([data[0], data[600], data[601]], dots.Select(d => d.Sample));
    }

    [Fact]
    public void FewPointsKeepDotsWithTooltips() => Sta.Run(() =>
    {
        var window = new TrendsWindow();
        window.Plot(level, [At(0, 1), At(1, 2), At(2, 3)], start, start.AddSeconds(2));
        var dots = Graph(window).Children.OfType<Ellipse>().ToArray();
        Assert.Equal(3, dots.Length);
        Assert.Equal("08:00:01　2 mm", dots[1].ToolTip);
        return Task.CompletedTask;
    });

    [Fact]
    public void ExportKeepsCsvFormatAndDoesNotOverlap() => Sta.Run(async () =>
    {
        string path = System.IO.Path.GetTempFileName();
        try
        {
            var window = new TrendsWindow { series = [(level, [At(0, 1.5), At(1, null, Quality.Bad)])] };
            window.status.Text = "2 筆";
            window.export.IsEnabled = true;
            var first = window.Export(path);
            Assert.False(window.export.IsEnabled);
            Assert.False(window.query.IsEnabled);
            Assert.True(window.Export(path).IsCompleted); // 第二次直接略過
            Assert.Equal("匯出中…", window.status.Text);
            await first;
            Assert.True(window.export.IsEnabled);
            Assert.True(window.query.IsEnabled);
            Assert.Equal("2 筆", window.status.Text);
            byte[] expected = [0xEF, 0xBB, 0xBF, .. System.Text.Encoding.UTF8.GetBytes(
                "TaiwanTime,Tag,Value,Unit,Quality\r\n" +
                "2026-12-23T08:00:00.0000000+08:00,LT-101,1.5,mm,Good\r\n" +
                "2026-12-23T08:00:01.0000000+08:00,LT-101,,mm,Bad\r\n")];
            Assert.Equal(expected, System.IO.File.ReadAllBytes(path));
        }
        finally { System.IO.File.Delete(path); }
    });

    [Fact]
    public void ExportFailureIsShownAndCanBeRetried() => Sta.Run(async () =>
    {
        var window = new TrendsWindow { series = [(level, Wave(10))] };
        window.export.IsEnabled = true;
        await window.Export(System.IO.Path.GetTempPath()); // 資料夾不能當成檔案寫入
        Assert.Equal("無法寫入檔案", window.status.Text);
        Assert.True(window.export.IsEnabled);
    });
}
