using Microsoft.Data.Sqlite;
using Scada.Server.Access;
using Shared;

namespace Scada.Server.Storage;

public static class EnergyReports
{
    public static void MapEnergyReports(this WebApplication app) =>
        app.MapGet("/api/reports/energy", (DateOnly date, string period, History history,
            LiveState state, CancellationToken stop) =>
        {
            if (date.Year is < 2 or > 9998 || period is not ("day" or "month" or "year"))
                return Results.BadRequest();
            if (!state.StorageAvailable) return Results.StatusCode(503);
            try { return Results.Ok(Calculate(history, date, period, DateTimeOffset.UtcNow, stop)); }
            catch (SqliteException) { return Results.StatusCode(503); }
        });

    public static EnergyPeriod[] Calculate(History history, DateOnly date, string period, DateTimeOffset now,
        CancellationToken stop = default)
    {
        var midnight = new DateTimeOffset(date.Year, date.Month, date.Day, 0, 0, 0, TimeSpan.FromHours(8));
        var month = midnight.AddDays(1 - date.Day);
        var year = month.AddMonths(1 - date.Month);
        var boundaries = period switch
        {
            "day" => Enumerable.Range(0, 25).Select(i => midnight.AddHours(i)).ToArray(),
            "month" => Enumerable.Range(0, DateTime.DaysInMonth(date.Year, date.Month) + 1)
                .Select(i => month.AddDays(i)).ToArray(),
            "year" => Enumerable.Range(0, 13).Select(i => year.AddMonths(i)).ToArray(),
            _ => throw new ArgumentException("無效報表類型", nameof(period))
        };
        var format = period switch { "day" => "yyyy-MM-dd HH:mm", "month" => "yyyy-MM-dd", _ => "yyyy-MM" };
        int count = boundaries.Length - 1;
        var energy = new double[count];
        var covered = new double[count];
        int index = 0;
        // 歷史資料至少每分鐘存一次。保留跨界樣本，與歷史趨勢相同，超過 63 秒視為缺測。
        var until = boundaries[^1].AddSeconds(63);
        HistoryPoint? previous = null;
        foreach (var point in history.PowerSamples(boundaries[0].AddSeconds(-63), until < now ? until : now, stop))
        {
            var left = previous;
            previous = point;
            if (left?.Quality != Quality.Good || point.Quality != Quality.Good ||
                left.Value is not double p0 || point.Value is not double p1) continue;
            var seconds = (point.Timestamp - left.Timestamp).TotalSeconds;
            if (seconds is <= 0 or > 63) continue;
            while (index < count && left.Timestamp >= boundaries[index + 1]) index++;
            // 相鄰有效樣本以直線內插，在整點、午夜或月底切開，分別積分成 kWh。
            for (int k = index; k < count && point.Timestamp > boundaries[k]; k++)
            {
                var start = left.Timestamp > boundaries[k] ? left.Timestamp : boundaries[k];
                var end = point.Timestamp < boundaries[k + 1] ? point.Timestamp : boundaries[k + 1];
                var duration = (end - start).TotalSeconds;
                var midpoint = (start - left.Timestamp).TotalSeconds + duration / 2;
                var meanMW = p0 + (p1 - p0) * midpoint / seconds;
                energy[k] += meanMW * duration * 1000 / 3600;
                covered[k] += duration;
            }
        }
        var rows = new EnergyPeriod[count];
        double sum = 0;
        for (int k = 0; k < count; k++)
        {
            sum += energy[k];
            rows[k] = new(boundaries[k].ToString(format, System.Globalization.CultureInfo.InvariantCulture),
                covered[k] > 0 ? energy[k] : null, covered[k] > 0 ? sum : null,
                covered[k], (boundaries[k+1] - boundaries[k]).TotalSeconds);
        }
        return rows;
    }
}
