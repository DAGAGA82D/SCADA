using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Scada.Server.Access;
using Scada.Server.Acquisition;
using Scada.Server.Alarms;
using Scada.Server.Operations;
using Scada.Server.Storage;
using Shared;

namespace Scada.Server.Tests;

public sealed class ShutdownTests : IDisposable
{
    readonly string folder = Directory.CreateTempSubdirectory().FullName;
    // 只接受連線、不回應的假控制器。每輪採集約 0.3 秒後逾時，得到 45 筆失效讀值。
    readonly TcpListener controller = new(IPAddress.Loopback, 0);
    readonly LiveState state = new();
    readonly LogSpy log = new();
    readonly History history;
    readonly AlarmEngine alarms;

    public ShutdownTests()
    {
        controller.Start();
        history = new History(Path.Combine(folder, "history.db"));
        alarms = new AlarmEngine(folder);
    }

    public void Dispose()
    {
        controller.Dispose();
        Directory.Delete(folder, true);
    }

    // 收集記錄訊息，讓測試能確認「佇列已滿」真的發生過。
    sealed class LogSpy : ILogger<LiveWorker>
    {
        public readonly ConcurrentQueue<string> Messages = new();
        public IDisposable? BeginScope<T>(T state) where T : notnull => null;
        public bool IsEnabled(LogLevel level) => true;
        public void Log<T>(LogLevel level, EventId id, T state, Exception? error, Func<T, Exception?, string> format) =>
            Messages.Enqueue(format(state, error));
    }

    LiveWorker Worker(TimeSpan period, int capacity = 60)
    {
        var builder = WebApplication.CreateBuilder();
        builder.Services.AddSignalR();
        var hub = builder.Build().Services.GetRequiredService<IHubContext<LiveHub>>();
        return new LiveWorker(new Collector(((IPEndPoint)controller.LocalEndpoint).Port), alarms, state, history,
            hub, log, new Sessions(folder), new DiJournal(folder)) { Period = period, QueueCapacity = capacity };
    }

    // 佔住寫入鎖，模擬磁碟忙碌。Dispose 時交易自動取消，鎖就會放開。
    SqliteConnection Lock(string file)
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = Path.Combine(folder, file), Pooling = false }.ToString());
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = "BEGIN IMMEDIATE";
        command.ExecuteNonQuery();
        return db;
    }

    static async Task Until(Func<bool> condition)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), "等待逾時");
            await Task.Delay(10);
        }
    }

    [Fact]
    public async Task LastSampleIsSavedOnNormalStop()
    {
        // 週期設為一小時，整個測試只會採集一次，這一筆就是最後一筆。
        using var worker = Worker(TimeSpan.FromHours(1));
        Task stopping;
        using (Lock("history.db"))
        {
            await worker.StartAsync(default);
            await Until(() => state.Latest != null);
            stopping = worker.StopAsync(default);
            Assert.Empty(history.Query("JT-301", DateTimeOffset.MinValue, 10)); // 停止時還沒寫入
        }
        await stopping;
        Assert.Equal(state.Latest!.Timestamp, Assert.Single(history.Query("JT-301", DateTimeOffset.MinValue, 10)).Timestamp);
    }

    [Fact]
    public async Task FullQueueDoesNotBlockAcquisition()
    {
        using var worker = Worker(TimeSpan.FromMilliseconds(10), capacity: 1);
        using (Lock("history.db"))
        {
            await worker.StartAsync(default);
            await Until(() => log.Messages.Any(m => m.StartsWith("歷史佇列已滿")));
            var sample = state.Latest;
            await Until(() => state.Latest != sample); // 佇列滿了，仍持續取得新資料
        }
        await worker.StopAsync(default);
    }

    [Fact]
    public async Task UnsavedAlarmsAreWrittenOnNormalStop()
    {
        using var worker = Worker(TimeSpan.FromHours(1));
        using (Lock("alarms.db"))
        {
            alarms.Update(new(DateTimeOffset.UtcNow, [new("XS-101", 1, 1, "", Quality.Good, 0, 1)]));
            await worker.StartAsync(default);
            await Until(() => state.StorageAvailable); // 歷史已寫入，表示這一輪採集完成
            await Until(() => alarms.IsCurrent);
            Assert.Empty(new AlarmEngine(folder).List()); // 警報還沒存進資料庫
        }
        await worker.StopAsync(default);
        Assert.Equal("XS-101", Assert.Single(new AlarmEngine(folder).List()).Tag);
    }

    [Fact]
    public async Task NamedEventStopsHostNormally()
    {
        if (!OperatingSystem.IsWindows()) return; // 具名事件只有 Windows 支援
        var name = @"Local\ScadaStop-" + Guid.NewGuid();
        using var signal = new EventWaitHandle(false, EventResetMode.ManualReset, name);
        var builder = Host.CreateEmptyApplicationBuilder(null);
        builder.Services.AddHostedService(services =>
            new StopSignal(name, services.GetRequiredService<IHostApplicationLifetime>()));
        using var host = builder.Build();
        await host.StartAsync();
        var stopped = host.WaitForShutdownAsync();
        await Task.Delay(100);
        Assert.False(stopped.IsCompleted); // 沒有訊號就不停止
        signal.Set();
        await stopped.WaitAsync(TimeSpan.FromSeconds(5));
    }
}
