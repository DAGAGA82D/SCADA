using Microsoft.Data.Sqlite;
using Shared;

namespace Scada.Server.Storage;

public sealed class History
{
    readonly string connectionString;

    public History(string filePath)
    {
        var path = Path.GetFullPath(filePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Pooling = false,
            DefaultTimeout = 2
        }.ToString();
        using var db = new SqliteConnection(connectionString);
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            -- 歷史查詢保留讀取當下的版本，採集端可同時提交下一批。
            PRAGMA journal_mode=WAL;
            CREATE TABLE IF NOT EXISTS history (
                tag TEXT NOT NULL,
                utc_ticks INTEGER NOT NULL,
                value REAL,
                quality INTEGER NOT NULL,
                PRIMARY KEY (tag, utc_ticks)
            ) WITHOUT ROWID;
            """;
        command.ExecuteNonQuery();
    }

    public void Save(Snapshot snapshot)
    {
        using var db = new SqliteConnection(connectionString);
        db.Open();
        // 整批一起提交，讀取端只會看到完整的採集結果。
        using var transaction = db.BeginTransaction();
        using var latest = db.CreateCommand();
        latest.Transaction = transaction;
        latest.CommandText = """
            SELECT utc_ticks, value, quality FROM history
            WHERE tag = $tag ORDER BY utc_ticks DESC LIMIT 1;
            """;
        var tag = latest.Parameters.Add("$tag", SqliteType.Text);
        using var insert = db.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = """
            INSERT INTO history(tag, utc_ticks, value, quality)
            VALUES($tag, $time, $value, $quality);
            """;
        insert.Parameters.AddWithValue("$time", snapshot.Timestamp.UtcTicks);
        var name = insert.Parameters.Add("$tag", SqliteType.Text);
        var value = insert.Parameters.Add("$value", SqliteType.Real);
        var quality = insert.Parameters.Add("$quality", SqliteType.Integer);

        foreach (var reading in snapshot.Readings)
        {
            tag.Value = reading.Tag;
            using (var reader = latest.ExecuteReader())
            {
                if (reader.Read() && !ShouldSave(Point(reader), snapshot.Timestamp, reading))
                    continue;
            }
            name.Value = reading.Tag;
            value.Value = (object?)reading.Value ?? DBNull.Value;
            quality.Value = (int)reading.Quality;
            insert.ExecuteNonQuery();
        }
        transaction.Commit();
    }

    static bool ShouldSave(HistoryPoint last, DateTimeOffset time, Reading reading)
    {
        if (time <= last.Timestamp) return false;
        if (time - last.Timestamp >= TimeSpan.FromSeconds(60)) return true;
        if (reading.Quality != last.Quality) return true;
        if (reading.Value is not double current || last.Value is not double previous)
            return reading.Value != last.Value;

        // 以最後寫入值為基準。十進位比較避免剛好 0.2% 時受浮點誤差影響。
        decimal threshold = ((decimal)reading.Max - (decimal)reading.Min) * 0.002m;
        return Math.Abs((decimal)current - (decimal)previous) > threshold;
    }

    static HistoryPoint Point(SqliteDataReader reader) => new(
        new DateTimeOffset(reader.GetInt64(0), TimeSpan.Zero),
        reader.IsDBNull(1) ? null : reader.GetDouble(1),
        (Quality)reader.GetInt32(2));

    // 依時間分批讀取，避免年報長時間鎖住採集端的 SQLite 寫入。
    internal IEnumerable<HistoryPoint> PowerSamples(DateTimeOffset from, DateTimeOffset until, CancellationToken stop)
    {
        using var db = new SqliteConnection(connectionString);
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            SELECT utc_ticks, value, quality FROM history
            WHERE tag='JT-301' AND utc_ticks >= $from AND utc_ticks <= $until
            ORDER BY utc_ticks LIMIT 4096;
            """;
        var cursor = command.Parameters.AddWithValue("$from", from.UtcTicks);
        command.Parameters.AddWithValue("$until", until.UtcTicks);
        while (true)
        {
            stop.ThrowIfCancellationRequested();
            long last = -1;
            using (var reader = command.ExecuteReader())
            {
                while (reader.Read())
                {
                    var sample = Point(reader);
                    last = sample.Timestamp.UtcTicks;
                    yield return sample;
                }
            }
            if (last < 0) yield break;
            cursor.Value = last + 1;
        }
    }

    public HistoryPoint[] Query(string tag, DateTimeOffset since, int limit)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        using var db = new SqliteConnection(connectionString);
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            SELECT utc_ticks, value, quality FROM history
            WHERE tag = $tag AND utc_ticks >= $since
            ORDER BY utc_ticks DESC LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$tag", tag);
        command.Parameters.AddWithValue("$since", since.UtcTicks);
        command.Parameters.AddWithValue("$limit", limit);
        using var reader = command.ExecuteReader();
        var points = new List<HistoryPoint>();
        while (reader.Read()) points.Add(Point(reader));
        points.Reverse();
        return points.ToArray();
    }
}
