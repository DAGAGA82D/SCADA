using Microsoft.Data.Sqlite;
using Shared;
using System.Text.Json;

namespace Scada.Server.Alarms;

// 只追加狀態變動，重啟時每條規則只需還原最後一次變動。
internal sealed class AlarmJournal
{
    readonly string connectionString;

    public AlarmJournal(string folder)
    {
        Directory.CreateDirectory(folder);
        connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(folder, "alarms.db"), Pooling = false, DefaultTimeout = 1
        }.ToString();
        using var db = new SqliteConnection(connectionString);
        db.Open();
        using var sql = db.CreateCommand();
        sql.CommandText = """
            CREATE TABLE IF NOT EXISTS alarm_events(
                seq INTEGER PRIMARY KEY, utc_ticks INTEGER NOT NULL,
                rule TEXT NOT NULL, event TEXT NOT NULL, item TEXT
            );
            CREATE INDEX IF NOT EXISTS alarm_rule ON alarm_events(rule, seq);
            """;
        sql.ExecuteNonQuery();
    }

    public Dictionary<string,AlarmItem> Restore()
    {
        using var db = new SqliteConnection(connectionString);
        db.Open();
        using var sql = db.CreateCommand();
        sql.CommandText = """
            SELECT rule, item FROM alarm_events
            WHERE seq IN (SELECT MAX(seq) FROM alarm_events GROUP BY rule)
            AND item IS NOT NULL;
            """;
        using var reader = sql.ExecuteReader();
        var result = new Dictionary<string,AlarmItem>();
        while (reader.Read())
            result.Add(reader.GetString(0), JsonSerializer.Deserialize<AlarmItem>(reader.GetString(1))!);
        return result;
    }

    public void Write(string key, DateTimeOffset time, string reason, AlarmItem? alarm)
    {
        using var db = new SqliteConnection(connectionString);
        db.Open();
        using var sql = db.CreateCommand();
        sql.CommandText = """
            INSERT INTO alarm_events(utc_ticks, rule, event, item)
            VALUES($time, $key, $event, $item)
            """;
        sql.Parameters.AddWithValue("$time", time.UtcTicks);
        sql.Parameters.AddWithValue("$key", key);
        sql.Parameters.AddWithValue("$event", reason);
        sql.Parameters.AddWithValue("$item", alarm == null ? DBNull.Value : JsonSerializer.Serialize(alarm));
        sql.ExecuteNonQuery();
    }
}
