using System.Threading.Channels;
using Microsoft.AspNetCore.SignalR;
using Scada.Server.Acquisition;
using Scada.Server.Operations;
using Scada.Server.Storage;
using Shared;

namespace Scada.Server.Access;

public sealed class LiveWorker(Collector collector, Scada.Server.Alarms.AlarmEngine alarms, LiveState state, History history,
    IHubContext<LiveHub> hub, ILogger<LiveWorker> log, Sessions sessions, DiJournal journal) : BackgroundService
{
    // 每秒採集一次，磁碟忙碌時最多暫存一分鐘。只有測試會改用較短的週期與較小的佇列。
    internal TimeSpan Period { get; init; } = TimeSpan.FromSeconds(1);
    internal int QueueCapacity { get; init; } = 60;

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        // 採集端放入佇列，寫入端另外取出存檔，因此寫得慢也不會拖住採集。
        var pending = Channel.CreateBounded<(Snapshot, DiEvent[])>(QueueCapacity);
        var writer = SaveHistory(pending.Reader);
        using var timer = new PeriodicTimer(Period);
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
                if (alarms.UnsavedCount is > 0 and var unsaved)
                    log.LogWarning("警報資料庫無法寫入，{Count} 筆紀錄待補寫", unsaved);
                var changes = journal.Detect(sample, sessions.DiSettings);
                if (!pending.Writer.TryWrite((sample, changes)))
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
            // 先補寫警報：最多等約一秒，不會被較久的歷史佇列拖到來不及。
            alarms.SaveUnsaved();
            await writer;
        }
    }

    // 不接收取消訊號：關閉時由 TryComplete 結束佇列，先把剩下的資料寫完才離開。
    async Task SaveHistory(ChannelReader<(Snapshot Sample, DiEvent[] Events)> queue)
    {
        await foreach (var (sample, changes) in queue.ReadAllAsync())
        {
            try { journal.Append(changes); }
            catch (Exception error) { log.LogError(error, "DI 事件寫入失敗 {Time}", sample.Timestamp); }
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
