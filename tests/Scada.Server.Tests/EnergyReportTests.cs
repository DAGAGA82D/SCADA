using Scada.Server.Storage;
using Shared;

namespace Scada.Server.Tests;

public sealed class EnergyReportTests : IDisposable
{
    readonly string folder = Directory.CreateTempSubdirectory().FullName;
    readonly History history;
    // UTC 16:00 = 臺灣 3 月 1 日午夜
    static readonly DateTimeOffset midnight = new(2024, 2, 29, 16, 0, 0, TimeSpan.Zero);
    public EnergyReportTests() => history = new History(Path.Combine(folder, "samples.db"));
    public void Dispose() => Directory.Delete(folder, true);

    void Save(double seconds, double? mw, Quality quality = Quality.Good) =>
        history.Save(new Snapshot(midnight.AddSeconds(seconds), [new Reading("JT-301", 3, mw, "MW", quality, -20, 130)]));

    EnergyPeriod[] Report(int month, int day, string period) =>
        EnergyReports.Calculate(history, new DateOnly(2024, month, day), period, midnight.AddDays(5));

    [Fact]
    public void ExactlySixtyThreeSecondsAcrossNewYearAreSplitButLongerGapIsExcluded()
    {
        var newYear = new DateTimeOffset(2025, 1, 1, 0, 0, 0, TimeSpan.FromHours(8));
        void Add(DateTimeOffset time) => history.Save(new Snapshot(time,
            [new Reading("JT-301", 3, 36, "MW", Quality.Good, -20, 130)]));
        Add(newYear.AddSeconds(-42));
        Add(newYear.AddSeconds(21));
        Add(newYear.AddSeconds(84).AddTicks(1));
        EnergyPeriod[] Year(int year) => EnergyReports.Calculate(history, new DateOnly(year, 1, 1),
            "year", newYear.AddMinutes(2));
        var december = Year(2024)[^1];
        var january = Year(2025)[0];
        Assert.Equal(42d, december.CoveredSeconds);
        Assert.Equal(420d, december.KWh);
        Assert.Equal(21d, january.CoveredSeconds);
        Assert.Equal(210d, january.CumulativeKWh);
    }

    [Fact]
    public void StoredValueIsHeldAcrossTaiwanMidnightWithoutDoubleCounting()
    {
        Save(-30, 60);
        Save(30, 0);
        var february = Report(2, 15, "month");
        Assert.Equal(29, february.Length);
        Assert.Equal("2024-02-29", february[^1].Period);
        Assert.Equal(500d, february[^1].KWh);
        Assert.Equal(500d, Report(3, 1, "day")[0].KWh);
        var year = Report(5, 6, "year");
        Assert.Equal(12, year.Length);
        Assert.Equal(29 * 86400d, year[1].PeriodSeconds);
        Assert.Equal(1000d, year[2].CumulativeKWh);
        Assert.Equal(30d, year[2].CoveredSeconds);
        Assert.Null(year[3].CumulativeKWh);
    }

    // 數值沒變就不存檔，所以跳機前的 100 MW 只有第 0 秒那一筆。
    [Fact]
    public void SteadyPowerBeforeTripIsFullyCounted()
    {
        for (int second = 0; second < 55; second++) Save(second, 100);
        Save(55, 0);
        Assert.Equal(100 * 55 * 1000 / 3600d, Report(3, 1, "day")[0].KWh!.Value, 6);
    }

    [Fact]
    public void SteadyPowerBeforeStationLossIsFullyCounted()
    {
        for (int second = 0; second < 55; second++) Save(second, 100);
        Save(55, null, Quality.Bad);
        Save(65, 100);
        var hour = Report(3, 1, "day")[0];
        Assert.Equal(100 * 55 * 1000 / 3600d, hour.KWh!.Value, 6);
        Assert.Equal(55d, hour.CoveredSeconds); // 失聯期間不補值
    }

    [Fact]
    public void ValueIsHeldUntilNextSampleOnlyWhenValidAndZeroPowerCountsAsCoverage()
    {
        Save(0, 90);
        Save(1, null, Quality.Bad);
        Save(2, 80);
        Save(3, 999, Quality.OutOfRange);
        Save(4, 0);
        Save(67, 0);
        Save(131, 40);
        Save(7200, -6);
        Save(7260, -6);
        var day = Report(3, 1, "day");
        Assert.Equal(24, day.Length);
        // 0–1 秒 90 MW、2–3 秒 80 MW（到失效為止都有採集到），4–67 秒為 0 MW。
        Assert.Equal(65d, day[0].CoveredSeconds);
        Assert.Equal(170 * 1000 / 3600d, day[0].KWh!.Value, 6);
        Assert.Null(day[1].KWh);
        Assert.Equal(-100d, day[2].KWh);
        Assert.Equal(170 * 1000 / 3600d - 100, day[2].CumulativeKWh!.Value, 6);
    }

    [Fact]
    public void BatchBoundariesKeepEverySampleInOrder()
    {
        var builder = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(folder, "samples.db"), Pooling = false
        };
        using var db = new Microsoft.Data.Sqlite.SqliteConnection(builder.ToString());
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            WITH RECURSIVE seconds(n) AS (
                VALUES(0) UNION ALL SELECT n + 1 FROM seconds WHERE n < 10800
            )
            INSERT INTO history(tag, utc_ticks, value, quality)
            SELECT 'JT-301', $start + n * 10000000, 36, 0 FROM seconds;
            """;
        command.Parameters.AddWithValue("$start", midnight.UtcTicks);
        command.ExecuteNonQuery();
        var day = Report(3, 1, "day");
        Assert.All(day.Take(3), row => Assert.Equal(3600d, row.CoveredSeconds));
        Assert.Equal(108000d, day[2].CumulativeKWh);
        Assert.Null(day[3].KWh);
    }

    [Fact]
    public void CurrentHourDoesNotExtrapolateBeyondMostRecentSample()
    {
        Save(-60, 90);
        Save(0, 90);
        Save(60, 90);
        Save(120, 90);
        var day = EnergyReports.Calculate(history, new DateOnly(2024, 3, 1), "day", midnight.AddSeconds(100));
        Assert.Equal(60d, day[0].CoveredSeconds);
        Assert.Equal(1500d, day[0].KWh);
        Assert.All(day.Skip(1), r => Assert.Null(r.KWh));
    }
}
