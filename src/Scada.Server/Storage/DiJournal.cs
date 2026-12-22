using Microsoft.Data.Sqlite;
using Shared;

namespace Scada.Server.Storage;

public sealed class DiJournal
{
    readonly string connectionString;
    readonly Dictionary<string, bool> previous = new();
    DateTimeOffset? lastSample;

    public DiJournal(string folder)
    {
        connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(folder, "di.db"), Pooling = false, DefaultTimeout = 2
        }.ToString();
        using var db = new SqliteConnection(connectionString);
        db.Open();
        using var sql = db.CreateCommand();
        sql.CommandText = """
            CREATE TABLE IF NOT EXISTS di_events(
                utc INTEGER NOT NULL, station INTEGER NOT NULL, tag TEXT NOT NULL, name TEXT NOT NULL,
                active INTEGER NOT NULL, alarm INTEGER NOT NULL, PRIMARY KEY(utc,tag)
            ) WITHOUT ROWID;
            """;
        sql.ExecuteNonQuery();
    }

    // 只比較連續且有效的兩次採集。重啟或資料中斷後的第一筆只建立基準。
    internal DiEvent[] Detect(Snapshot sample, IReadOnlyList<DiSetting> settings)
    {
        if (sample.Timestamp <= lastSample) return [];
        if (sample.Timestamp - lastSample >= TimeSpan.FromSeconds(3)) previous.Clear();
        lastSample = sample.Timestamp;
        var changes = new List<DiEvent>();
        foreach (var p in settings)
        {
            var reading = sample.Readings.FirstOrDefault(r => r.Tag == p.Tag && r.Station == p.Station);
            if (reading is not { Quality: Quality.Good, Value: 0 or 1 })
            {
                previous.Remove(p.Tag);
                continue;
            }
            bool active = reading.Value == 1;
            if (previous.TryGetValue(p.Tag, out bool before) && before != active)
                changes.Add(new(sample.Timestamp, p.Station, p.Tag, p.Name, active, p.Enabled));
            previous[p.Tag] = active;
        }
        return changes.ToArray();
    }

    internal void Append(DiEvent[] changes)
    {
        if (changes.Length == 0) return;
        using var db = new SqliteConnection(connectionString);
        db.Open();
        using var tx = db.BeginTransaction();
        foreach (var e in changes)
        {
            using var sql = db.CreateCommand();
            sql.Transaction = tx;
            sql.CommandText = """
                INSERT INTO di_events(utc,station,tag,name,active,alarm)
                VALUES($utc,$station,$tag,$name,$active,$alarm)
                """;
            sql.Parameters.AddWithValue("$utc", e.Timestamp.UtcTicks);
            sql.Parameters.AddWithValue("$station", e.Station);
            sql.Parameters.AddWithValue("$tag", e.Tag);
            sql.Parameters.AddWithValue("$name", e.Name);
            sql.Parameters.AddWithValue("$active", e.Active);
            sql.Parameters.AddWithValue("$alarm", e.Alarm);
            sql.ExecuteNonQuery();
        }
        tx.Commit();
    }

    internal DiEvent[] Query(DateTimeOffset from, DateTimeOffset to, int? station, bool alarmOnly)
    {
        using var db = new SqliteConnection(connectionString);
        db.Open();
        using var sql = db.CreateCommand();
        sql.CommandText = """
            SELECT utc, station, tag, name, active, alarm FROM di_events
            WHERE utc BETWEEN $from AND $to AND ($station=0 OR station=$station)
              AND ($alarm=0 OR alarm=1)
            ORDER BY utc DESC, tag DESC LIMIT 10000
            """;
        sql.Parameters.AddWithValue("$from", from.UtcTicks);
        sql.Parameters.AddWithValue("$to", to.UtcTicks);
        sql.Parameters.AddWithValue("$station", station ?? 0);
        sql.Parameters.AddWithValue("$alarm", alarmOnly);
        using var reader = sql.ExecuteReader();
        var result = new List<DiEvent>();
        while (reader.Read())
            result.Add(new(new DateTimeOffset(reader.GetInt64(0), TimeSpan.Zero), reader.GetInt32(1),
                reader.GetString(2), reader.GetString(3), reader.GetBoolean(4), reader.GetBoolean(5)));
        return result.ToArray();
    }
}
