using System.Globalization;
using System.IO;
using System.Net.Http;
using System.Net.Http.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Media;
using Microsoft.Win32;
using Shared;

namespace Scada.Hmi;

public class ReportsWindow : Window
{
    static readonly HttpClient api = new(new HttpClientHandler { UseProxy = false, AllowAutoRedirect = false })
    {
        BaseAddress = new Uri("http://127.0.0.1:15030/api/"),
        Timeout = TimeSpan.FromMinutes(2)
    };
    static readonly string[] periods = ["day", "month", "year"];
    static readonly string[] names = ["日報", "月報", "年報"];
    internal static readonly string[] Headers = ["期間起點（臺灣）", "估算電量 kWh", "期內累計 kWh", "有效秒數", "全期涵蓋率"];
    internal const string Note = "JT-301 淨功率按實際時間累計，兩筆紀錄之間沿用前一筆功率。只計前一筆有效且間隔 ≤ 63 秒的區段，缺測及未來時段不補值。";
    readonly DatePicker date = new() { SelectedDate = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).Date,
        DisplayDateStart = new DateTime(2, 1, 1), DisplayDateEnd = new DateTime(9998, 12, 31), Width = 160 };
    readonly WrapPanel tools = new() { Margin = new Thickness(10) };
    readonly DataGrid grid = new() { IsReadOnly = true, CanUserSortColumns = false, AutoGenerateColumns = false,
        HeadersVisibility = DataGridHeadersVisibility.Column, Margin = new Thickness(16, 0, 16, 0),
        RowHeight = 29, Background = Brushes.WhiteSmoke, AlternatingRowBackground = Brushes.WhiteSmoke,
        ColumnWidth = new DataGridLength(1, DataGridLengthUnitType.Star) };
    readonly TextBlock status = new() { Foreground = Brushes.White, Margin = new Thickness(16,10,16,6) };
    readonly Button[] modes = new Button[3];
    readonly Button print, export;
    readonly CancellationTokenSource stop = new();
    int mode;
    EnergyPeriod[] rows = [];
    string summary = "";

    public ReportsWindow()
    {
        Title = "電力報表";
        Width = 1030; Height = 790; MinWidth = 830; MinHeight = 440;
        FontSize = 15;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        MonitorStyle.Apply(this);
        var root = new DockPanel();
        var title = new TextBlock { Text = "電力報表　／　發電機組", TextAlignment = TextAlignment.Center,
            Background = MonitorStyle.Banner(), Foreground = Brushes.White, Padding = new Thickness(16), FontSize = 21 };
        DockPanel.SetDock(title, Dock.Top);
        root.Children.Add(title);
        tools.Children.Add(new TextBlock { Text = "日期", Margin = new Thickness(8), Foreground = Brushes.White });
        date.Margin = new Thickness(4);
        tools.Children.Add(date);
        Add("查詢", async (_, _) => await Query());
        for (int i = 0; i < names.Length; i++)
        {
            int chosen = i;
            modes[i] = Add(names[i], async (_, _) => { mode = chosen; await Query(); });
        }
        print = Add("列印", Print);
        export = Add("匯出 Excel", Export);
        DockPanel.SetDock(tools, Dock.Top);
        root.Children.Add(tools);
        DockPanel.SetDock(status, Dock.Top);
        root.Children.Add(status);
        var note = new TextBlock { Text = Note, Foreground = Brushes.LightBlue, Margin = new Thickness(16),
            TextWrapping = TextWrapping.Wrap };
        DockPanel.SetDock(note, Dock.Bottom);
        root.Children.Add(note);
        grid.ColumnHeaderStyle = new Style(typeof(DataGridColumnHeader))
        {
            Setters = { new Setter(BackgroundProperty, Brushes.LightBlue),
                new Setter(PaddingProperty, new Thickness(8)), new Setter(FontWeightProperty, FontWeights.Bold) }
        };
        string[] props = ["Period", "Power", "Total", "Seconds", "Coverage"];
        for (int i = 0; i < Headers.Length; i++)
            grid.Columns.Add(new DataGridTextColumn { Header = Headers[i], Binding = new Binding(props[i]) });
        root.Children.Add(grid);
        Content = root;
        date.SelectedDateChanged += (_, _) => Reset();
        Loaded += async (_, _) => await Query();
        Closed += (_, _) => stop.Cancel();
    }

    Button Add(string text, RoutedEventHandler click)
    {
        var button = new Button { Content = text, Margin = new Thickness(4), Padding = new Thickness(17,5,17,5) };
        button.Click += click;
        tools.Children.Add(button);
        return button;
    }

    void Reset()
    {
        rows = [];
        grid.ItemsSource = null;
        print.IsEnabled = export.IsEnabled = false;
        status.Text = "請選擇日期並查詢";
    }

    async Task Query()
    {
        Reset();
        if (date.SelectedDate is not DateTime day) return;
        for (int i = 0; i < modes.Length; i++)
            modes[i].Background = mode == i ? Brushes.LightPink : Brushes.LightBlue;
        tools.IsEnabled = false;
        status.Text = "正在讀取歷史資料…";
        try
        {
            string path = FormattableString.Invariant($"reports/energy?date={day:yyyy-MM-dd}&period={periods[mode]}");
            rows = await api.GetFromJsonAsync<EnergyPeriod[]>(path, stop.Token) ?? [];
            var label = day.ToString(new[] { "yyyy-MM-dd", "yyyy-MM", "yyyy" }[mode], CultureInfo.InvariantCulture);
            double seconds = rows.Sum(r => r.CoveredSeconds);
            string totals = seconds > 0
                ? $"估算淨電量 {rows.Sum(r => r.KWh):N3} kWh　全期涵蓋率 {seconds / rows.Sum(r => r.PeriodSeconds):P3}"
                : "沒有有效區間";
            summary = $"{label} {names[mode]}　{totals}";
            status.Text = summary;
            grid.ItemsSource = rows.Select(r => new { r.Period, Power = r.KWh?.ToString("N3") ?? "—",
                Total = r.CumulativeKWh?.ToString("N3") ?? "—", Seconds = r.CoveredSeconds.ToString("N2"),
                Coverage = (r.CoveredSeconds / r.PeriodSeconds).ToString("P3") }).ToArray();
            print.IsEnabled = export.IsEnabled = seconds > 0;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or System.Text.Json.JsonException)
        {
            status.Text = "查詢失敗，請檢查伺服器及歷史資料庫。";
        }
        finally { tools.IsEnabled = true; }
    }

    void Export(object sender, RoutedEventArgs e)
    {
        var picker = new SaveFileDialog { Filter = "Excel 活頁簿|*.xlsx", FileName = summary.Split('　')[0] + ".xlsx" };
        if (picker.ShowDialog(this) != true) return;
        try
        {
            EnergyWorkbook.Write(picker.FileName, summary, rows);
            status.Text = summary + "　已匯出";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { status.Text = summary + "　無法寫入檔案"; }
    }

    void Print(object sender, RoutedEventArgs e)
    {
        try
        {
            var printer = new PrintDialog();
            if (printer.ShowDialog() != true) return;
            var document = BuildPrintDocument(summary, rows, FontFamily, printer.PrintableAreaWidth, printer.PrintableAreaHeight);
            printer.PrintDocument(((IDocumentPaginatorSource)document).DocumentPaginator, summary);
        }
        catch (Exception ex) when (ex is System.Printing.PrintSystemException or InvalidOperationException or IOException)
        { status.Text = summary + "　無法列印，請檢查印表機"; }
    }

    internal static FlowDocument BuildPrintDocument(string summary, EnergyPeriod[] rows,
        FontFamily font, double width, double height)
    {
        var document = new FlowDocument { FontFamily = font, FontSize = 11, PagePadding = new Thickness(20),
            PageWidth = width, PageHeight = height,
            ColumnWidth = width };
        document.Blocks.Add(new Paragraph(new Run(summary)) { FontSize = 15 });
        var table = new Table();
        var group = new TableRowGroup();
        table.RowGroups.Add(group);
        void AddLine(params string[] cells)
        {
            var line = new TableRow();
            foreach (var value in cells)
                line.Cells.Add(new TableCell(new Paragraph(new Run(value)) { Margin = new Thickness(2) }));
            group.Rows.Add(line);
        }
        AddLine(Headers);
        foreach (var r in rows)
            AddLine(r.Period, r.KWh?.ToString("N3") ?? "—", r.CumulativeKWh?.ToString("N3") ?? "—",
                r.CoveredSeconds.ToString("N2"), (r.CoveredSeconds/r.PeriodSeconds).ToString("P3"));
        document.Blocks.Add(table);
        document.Blocks.Add(new Paragraph(new Run(Note)));
        return document;
    }
}
