using Microsoft.AspNetCore.Http;
using Scada.Server.Operations;
using Microsoft.Data.Sqlite;
using Scada.Server.Alarms;
using Shared;

namespace Scada.Server.Tests;

public sealed class AlarmTests : IDisposable
{
    sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    readonly string folder = Directory.CreateTempSubdirectory().FullName;
    readonly Clock clock = new();
    readonly AlarmEngine engine;
    public AlarmTests() => engine = new AlarmEngine(folder, clock);
    public void Dispose() => Directory.Delete(folder, true);

    void Tick(params Reading[] points)
    {
        engine.Update(new Snapshot(clock.Now, points));
        clock.Now = clock.Now.AddSeconds(1);
    }

    static Reading Level(double? value) => new("LT-101", 1, value, "mm", value == null ? Quality.Bad : Quality.Good, -400, 400);
    static Reading Signal(string tag, double value) => new(tag, 1, value, "", Quality.Good, 0, 1);
    static Reading Reject(int count) => new("REJECT_3", 3, count, "", Quality.Good, 0, 65535);

    [Fact]
    public void DeadbandAcknowledgmentAndRecoverySurviveRestart()
    {
        Tick(Level(-100));
        var alarm = Assert.Single(engine.List());
        Assert.Equal("未確認", alarm.State);
        Tick(Level(-92.1));
        Assert.True(engine.Ack(alarm.Id));
        Assert.False(engine.Ack(alarm.Id));
        Tick(Level(null));
        Assert.Equal("已確認", Assert.Single(new AlarmEngine(folder).List()).State);
        Tick(Level(-92));
        Assert.Empty(new AlarmEngine(folder).List());
        Tick(Level(100));
        Tick(Level(92));
        var recovered = Assert.Single(engine.List());
        Assert.Equal("已恢復但未確認", recovered.State);
        Assert.False(engine.Ack(alarm.Id));
        Assert.True(engine.Ack(recovered.Id));
        Assert.Empty(engine.List());
    }

    [Fact]
    public void ShelfExpiresWithJournalEntry()
    {
        Tick(Level(150));
        var id = Assert.Single(engine.List()).Id;
        Assert.False(engine.Shelve(id, 481));
        Assert.False(engine.Shelve(id, 0));
        Assert.True(engine.Shelve(id, 480));
        var restored = new AlarmEngine(folder, clock);
        clock.Now = clock.Now.AddMinutes(479);
        Assert.NotNull(Assert.Single(restored.List()).ShelvedUntil);
        clock.Now = clock.Now.AddMinutes(1);
        Assert.Null(Assert.Single(restored.List()).ShelvedUntil);
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = Path.Combine(folder,"alarms.db"), Pooling = false }.ToString());
        db.Open();
        using var query = db.CreateCommand();
        query.CommandText = "SELECT COUNT(*) FROM alarm_events WHERE event = '擱置到期'";
        Assert.Equal(1L, query.ExecuteScalar());
    }

    [Fact]
    public void TripSuppressesSecondaryFuelPressureButKeepsOilAndFirstCause()
    {
        var fuel = new Reading("PT-104", 1, 100, "kPa", Quality.Good, 0, 500);
        var oil = new Reading("PT-202", 2, 0.08, "MPa", Quality.Good, 0, 0.4);
        Tick(fuel, oil, Signal("XS-101", 1), Signal("FIRST_OUT", 1));
        Assert.DoesNotContain(engine.List(), x => x.Tag == fuel.Tag);
        Assert.Contains(engine.List(), x => x.Tag == oil.Tag && x.Priority == "緊急");
        Tick(fuel, Signal("XS-101", 1), Signal("FIRST_OUT", 8));
        Assert.Contains(engine.List(), x => x.Tag == fuel.Tag);
    }

    [Fact]
    public void T05AndT06ControllerDeviationAndVacuum()
    {
        var vacuum = new Reading("PT-201", 2, 12, "kPa", Quality.Good, 0, 110);
        Tick(Signal("DEVIATION", 1), vacuum);
        Assert.Contains(engine.List(), x => x.Tag == "LT-101A/B/C");
        Assert.Contains(engine.List(), x => x.Tag == vacuum.Tag);
        Tick(vacuum with { Value = 10.91 });
        Assert.Contains(engine.List(), x => x.Tag == vacuum.Tag && x.State == "未確認");
        Tick(vacuum with { Value = 10.9 });
        Assert.Contains(engine.List(), x => x.Tag == vacuum.Tag && x.State == "已恢復但未確認");
    }

    [Fact]
    public void TripIsListedWhileJournalIsLockedAndPersistedAfterwards()
    {
        using (var db = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = Path.Combine(folder, "alarms.db"), Pooling = false }.ToString()))
        {
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = "BEGIN IMMEDIATE"; // 佔住寫入鎖，模擬磁碟忙碌或檔案被鎖住
            command.ExecuteNonQuery();
            var watch = System.Diagnostics.Stopwatch.StartNew();
            Tick(Signal("XS-101", 1), Signal("XS-201", 1), Level(150));
            // 三筆警報只等一次逾時（約 1 秒），否則採集會被拖到超過 3 秒失效。
            Assert.InRange(watch.Elapsed.TotalSeconds, 0, 2.5);
            var trip = Assert.Single(engine.List(), a => a.Tag == "XS-101");
            Assert.Contains(engine.List(), a => a.Tag == "LT-101");
            // 操作員的確認若無法留下紀錄，就不能生效。
            Assert.Throws<SqliteException>(() => engine.Ack(trip.Id));
            Assert.Equal("未確認", Assert.Single(engine.List(), a => a.Tag == "XS-101").State);
            Assert.Empty(new AlarmEngine(folder, clock).List());
            command.CommandText = "ROLLBACK";
            command.ExecuteNonQuery();
        }
        Assert.Equal(3, engine.UnsavedCount);
        Tick(Signal("XS-101", 1), Signal("XS-201", 1), Level(150));
        Assert.Equal(0, engine.UnsavedCount);
        Assert.Equal(engine.List(), new AlarmEngine(folder, clock).List());
        Assert.Equal(3, engine.List().Length);
    }

    [Fact]
    public void ListIsNotCurrentUnlessEvaluatedWithinThreeSeconds()
    {
        Assert.False(engine.IsCurrent); // 啟動後尚未判斷過
        Tick(Level(0));
        Assert.True(engine.IsCurrent);
        clock.Now = clock.Now.AddSeconds(2);
        Assert.False(engine.IsCurrent);
        clock.Now = clock.Now.AddHours(-1); // 系統時鐘被往回調
        Assert.False(engine.IsCurrent);
    }

    [Fact]
    public async Task RejectedLimitRequestDoesNotBlockAlarmsWhileAuditIsLocked()
    {
        var observed = new ObservedClock();
        var sessions = new Sessions(folder, observed);
        Tick(Level(0));
        using var db = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = Path.Combine(folder, "operations.db"), Pooling = false }.ToString());
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = "BEGIN IMMEDIATE";
        command.ExecuteNonQuery();
        int reads = observed.Reads;
        var rejected = Waiting.OnThread(() => engine.Configure(new DefaultHttpContext(), sessions, new("LT-101.L", -120)));
        await observed.WaitForReads(reads + 1); // 已走到寫稽核，正在等資料庫
        var listing = Waiting.OnThread(engine.List);
        bool answered = await Task.WhenAny(listing, Task.Delay(3000)) == listing;
        command.CommandText = "ROLLBACK";
        command.ExecuteNonQuery();
        Assert.Equal(401, await rejected);
        Assert.True(answered, "警報清單被稽核寫入卡住");
    }

    [Fact]
    public void T09OnlyFailedStationAfterThreeMisses()
    {
        Tick(Level(0), Reject(0));
        Tick(Level(null), Reject(0));
        Tick(Level(null), Reject(0));
        Assert.Empty(engine.List());
        Tick(Level(null), Reject(0));
        var item = Assert.Single(engine.List());
        Assert.Equal("COMM_1", item.Tag);
        Assert.Equal("緊急", item.Priority);
        Tick(Level(0), Reject(0));
        Assert.Equal("已恢復但未確認", Assert.Single(engine.List()).State);
    }

    [Fact]
    public void LocalRejectionBeforeFirstSampleDoesNotHideNewRejectionAfterControllerRestart()
    {
        // 伺服器先收到本機命令的拒絕回覆，之後才第一次讀到累計次數。
        engine.MarkLocalRejection(3, 1);
        Tick(Reject(1));
        Tick(Reject(1));
        Assert.Empty(engine.List());
        Tick(Reject(0)); // 控制器重新啟動
        Tick(Reject(0));
        Assert.Empty(engine.List());
        Tick(Reject(1)); // 新的一次，不是先前那筆本機命令
        Tick(Reject(1));
        Assert.Equal("REJECT_3", Assert.Single(engine.List()).Tag);
    }

    [Fact]
    public void T11DistinguishesLocalAndExternalRejections()
    {
        Tick(Reject(17));
        Tick(Reject(18));
        engine.MarkLocalRejection(3, 18);
        Tick(Reject(18));
        Assert.Empty(engine.List());
        engine.MarkLocalRejection(3, 19);
        Tick(Reject(20));
        Tick(Reject(20));
        var item = Assert.Single(engine.List());
        Assert.Equal("REJECT_3", item.Tag);
        Assert.Equal("緊急", item.Priority);
        Assert.Contains("未授權寫入", item.Message);
        Tick(Reject(20));
        Assert.Equal("已恢復但未確認", Assert.Single(engine.List()).State);
    }
    [Fact]
    public void EngineerLimitsAreAuditedAndSurviveRestart()
    {
        var sessions = new Sessions(folder);
        var context = new DefaultHttpContext();
        void Login(string role)
        {
            var row = File.ReadLines(Path.Combine(folder, "accounts.txt")).Single(s => s.StartsWith(role + "\t"));
            var login = sessions.Login(new LoginRequest(role, row.Split('\t')[1]));
            context.Request.Headers.Authorization = "Bearer " + login!.Token;
        }
        int Configure(string key, decimal value) => engine.Configure(context, sessions, new LimitRequest(key,value));
        Assert.Equal(401, Configure("LT-101.H", 120));
        Login("Supervisor");
        Assert.Equal(403, Configure("LT-101.H", 120));
        Login("Engineer");
        Assert.Equal(400, Configure("LT-101.H", 401));
        Assert.Equal(400, Configure("LT-101.H", -95));
        Assert.Equal(400, Configure("XS-101", 0));
        Assert.Equal(200, Configure("LT-101.H", 120.5m));
        var restored = new AlarmEngine(folder, clock);
        var setting = restored.Settings().Single(s => s.Key == "LT-101.H");
        Assert.Equal(100m, setting.DefaultValue);
        Assert.Equal(120.5m, setting.Value);
        restored.Update(new Snapshot(clock.Now,[Level(120)]));
        Assert.Empty(restored.List());
        restored.Update(new Snapshot(clock.Now.AddSeconds(1),[Level(120.5)]));
        Assert.Single(restored.List());
        Assert.Contains(sessions.Recent(), row => row.Result == "403 拒絕" && row.Action.Contains("LT-101.H"));
        Assert.Contains(sessions.Recent(), row => row.Result == "200 成功" && row.Action.Contains("LT-101.H"));
    }
}
