using Scada.Server.Storage;
using Shared;

namespace Scada.Server.Tests;

public sealed class HistoryTests : IDisposable
{
    readonly string folder = Directory.CreateTempSubdirectory().FullName;
    readonly DateTimeOffset start = new(2026, 12, 22, 8, 0, 0, TimeSpan.FromHours(8));
    History Open() => new(Path.Combine(folder, "samples.db"));
    public void Dispose() => Directory.Delete(folder, true);

    Snapshot Sample(int seconds, double? value, Quality quality = Quality.Good) =>
        new(start.AddSeconds(seconds), [new Reading("JT-301", 3, value, "MW", quality, -20, 130)]);

    [Fact]
    public void DeadbandUsesLastStoredValueAcrossRestarts()
    {
        var db = Open();
        db.Save(Sample(0, 90));
        db.Save(Sample(1, 90.2));
        db.Save(Sample(2, 90.3)); // 量程 150 MW，剛好 0.2% 不寫入
        Open().Save(Sample(3, 90.4));
        db.Save(Sample(62, 90.4));
        db.Save(Sample(63, 90.4));
        var points = db.Query("JT-301", start, 10);
        Assert.Equal(new[] { 0, 3, 63 }, points.Select(p => (int)(p.Timestamp - start).TotalSeconds));
        Assert.All(points, p => Assert.Equal(TimeSpan.Zero, p.Timestamp.Offset));
    }

    [Fact]
    public void QualityTransitionsArePreservedAndLatestRowsAreOrdered()
    {
        var db = Open();
        db.Save(Sample(0, 130));
        db.Save(Sample(1, 130.1, Quality.OutOfRange));
        db.Save(Sample(2, null, Quality.Bad));
        db.Save(Sample(3, null, Quality.Bad));
        db.Save(Sample(4, 130));
        db.Save(Sample(4, 10));
        db.Save(Sample(1, 20));
        Assert.Equal(4, db.Query("JT-301", start, 100).Length);
        Assert.Equal(Quality.OutOfRange, db.Query("JT-301", start.AddSeconds(1), 10)[0].Quality);
        var points = db.Query("JT-301", start, 2);
        Assert.Equal(new HistoryPoint(start.AddSeconds(2), null, Quality.Bad), points[0]);
        Assert.Equal(new HistoryPoint(start.AddSeconds(4), 130, Quality.Good), points[1]);
        Assert.Empty(db.Query("JT-301' OR 1=1 --", start, 10));
        Assert.Throws<ArgumentOutOfRangeException>(() => db.Query("JT-301", start, -1));
    }

    [Fact]
    public void FailureOnSecondPointRollsBackWholeSnapshot()
    {
        var history = Open();
        using var db = new Microsoft.Data.Sqlite.SqliteConnection(
            $"Data Source={Path.Combine(folder, "samples.db")};Pooling=False");
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            CREATE TRIGGER broken BEFORE INSERT ON history WHEN NEW.tag='B'
            BEGIN SELECT RAISE(ABORT,'test'); END;
            """;
        command.ExecuteNonQuery();
        var sample = new Snapshot(start, [
            new("A", 1, 1, "", Quality.Good, 0, 1),
            new("B", 1, 0, "", Quality.Good, 0, 1)
        ]);
        Assert.Throws<Microsoft.Data.Sqlite.SqliteException>(() => history.Save(sample));
        Assert.Empty(history.Query("A", start, 10));
        command.CommandText = "DROP TRIGGER broken";
        command.ExecuteNonQuery();
        history.Save(sample);
        Assert.Single(history.Query("A", start, 10));
        Assert.Single(history.Query("B", start, 10));
    }

    [Fact]
    public void ActiveReadKeepsItsSnapshotWithoutBlockingNextCommit()
    {
        var history = Open();
        history.Save(Sample(0, 90));
        using var db = new Microsoft.Data.Sqlite.SqliteConnection(
            $"Data Source={Path.Combine(folder, "samples.db")};Pooling=False");
        db.Open();
        using var read = db.BeginTransaction(deferred: true);
        using var count = db.CreateCommand();
        count.Transaction = read;
        count.CommandText = "SELECT COUNT(*) FROM history";
        Assert.Equal(1L, count.ExecuteScalar());

        // 保持舊查詢開啟，下一批仍要能提交。新查詢才看得到第二筆。
        history.Save(Sample(1, 92));
        Assert.Equal(1L, count.ExecuteScalar());
        Assert.Equal(2, history.Query("JT-301", start, 10).Length);
    }

    [Fact]
    public async Task ReadersCanQueryDuringWrites()
    {
        var db = Open();
        var writer = Task.Run(() =>
        {
            for (int i = 0; i < 20; i++)
                db.Save(new Snapshot(start.AddSeconds(i),
                    [new Reading("A", 1, i, "mm", Quality.Good, 0, 100),
                     new Reading("B", 1, -i, "mm", Quality.Good, -100, 0)]));
        });
        try
        {
            for (int i = 0; i < 20; i++)
            {
                var points = db.Query("A", start, 20);
                Assert.Equal(Enumerable.Range(0, points.Length).Select(n => (double?)n), points.Select(p => p.Value));
            }
        }
        finally { await writer; }
        Assert.Equal(20, db.Query("A", start, 20).Length);
        Assert.Equal(-19, db.Query("B", start, 1)[0].Value);
    }
}
