using System.Threading.Channels;
using Microsoft.AspNetCore.SignalR;
using Scada.Server.Acquisition;
using Scada.Server.Storage;
using Shared;

namespace Scada.Server.Access;

public sealed class LiveWorker(Collector collector, Scada.Server.Alarms.AlarmEngine alarms, LiveState state, History history,
    IHubContext<LiveHub> hub, ILogger<LiveWorker> log) : BackgroundService
{
    // 磁碟忙碌時最多暫存一分鐘。寫入端不佔用採集迴圈。
    readonly Channel<Snapshot> pending = Channel.CreateBounded<Snapshot>(60);

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        var writer = SaveHistory(stop);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        try
        {
            do
            {
                var sample = new Snapshot(DateTimeOffset.UtcNow, collector.Read())
                {
                    Limits = alarms.Settings().ToDictionary(x => x.Key, x => x.Value)
                };
                state.Latest = sample;
                try { alarms.Update(sample with { Readings = [..sample.Readings, ..collector.Counters] }); }
                catch (Exception error) { log.LogError(error, "警報更新失敗"); }
                if (!pending.Writer.TryWrite(sample))
                    log.LogWarning("歷史佇列已滿，略過 {Time}", sample.Timestamp);
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
                timeout.CancelAfter(TimeSpan.FromSeconds(1));
                try
                {
                    await hub.Clients.All.SendAsync("Snapshot", sample, timeout.Token);
                }
                catch (OperationCanceledException) when (!stop.IsCancellationRequested)
                {
                    log.LogWarning("推送逾時");
                }
            } while (await timer.WaitForNextTickAsync(stop));
        }
        finally
        {
            pending.Writer.TryComplete();
            await writer;
        }
    }

    async Task SaveHistory(CancellationToken stop)
    {
        await foreach (var sample in pending.Reader.ReadAllAsync(stop))
        {
            try
            {
                history.Save(sample);
                state.StorageAvailable = true;
            }
            catch (Exception error)
            {
                state.StorageAvailable = false;
                log.LogError(error, "歷史寫入失敗 {Time}", sample.Timestamp);
            }
        }
    }
}
