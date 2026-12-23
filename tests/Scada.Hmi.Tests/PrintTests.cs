using System.Windows.Documents;
using System.Windows.Media;
using Shared;

namespace Scada.Hmi.Tests;

public sealed class PrintTests
{
    [Fact]
    public void PaginatedReportKeepsSummaryColumnsMissingValuesAndNote() => Sta.Run(() =>
    {
        var rows = Enumerable.Range(1, 31)
            .Select(day => new EnergyPeriod($"2026-12-{day:00}", day == 1 ? null : 0, 12.5, 30, 60)).ToArray();
        var report = ReportsWindow.BuildPrintDocument("12 月電量", rows, new FontFamily("Segoe UI"), 760, 480);
        string Text(TextElement e) => new TextRange(e.ContentStart, e.ContentEnd).Text.Trim();
        Assert.Equal("12 月電量", Text(report.Blocks.FirstBlock!));
        var table = Assert.Single(report.Blocks.OfType<Table>());
        var lines = table.RowGroups[0].Rows;
        Assert.Equal(32, lines.Count);
        Assert.Equal(ReportsWindow.Headers, lines[0].Cells.Select(Text));
        Assert.Equal("—", Text(lines[1].Cells[1]));
        Assert.Equal(new[] { "2026-12-31", 0d.ToString("N3"), 12.5.ToString("N3"),
            30d.ToString("N2"), 0.5.ToString("P3") }, lines[31].Cells.Select(Text));
        Assert.Equal(ReportsWindow.Note, Text(report.Blocks.LastBlock!));

        var pages = ((IDocumentPaginatorSource)report).DocumentPaginator;
        pages.ComputePageCount();
        Assert.True(pages.PageCount > 1);
        for (int i = 0; i < pages.PageCount; i++)
        {
            using var page = pages.GetPage(i);
            Assert.NotNull(page.Visual);
        }
        return Task.CompletedTask;
    });
}
