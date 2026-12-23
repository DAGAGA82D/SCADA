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
    static Canvas Graph(TrendsWindow window) => (Canvas)((Viewbox)window.charts.Children[1]).Child;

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
