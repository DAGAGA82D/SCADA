namespace Scada.Server.Access;

// 等待啟動腳本發出「請停止」的訊號，讓伺服器有機會把還沒寫入的資料存完。
// 具名事件是 Windows 核心物件，只有同一位使用者的本機程式能觸發，網頁無法觸發，
// 所以不需要另外開一個沒有驗證的 HTTP 停機端點。
public sealed class StopSignal(string name, IHostApplicationLifetime lifetime) : IHostedService
{
    EventWaitHandle? signal;
    RegisteredWaitHandle? waiting;

    public Task StartAsync(CancellationToken stop)
    {
        if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("具名事件只支援 Windows");
        // 事件由腳本先建立，這裡只開啟。名稱錯誤時直接啟動失敗，不要等到停機才發現訊號無效。
        signal = EventWaitHandle.OpenExisting(name);
        // 交給執行緒集區等待，不必為此占用一條執行緒。
        waiting = ThreadPool.RegisterWaitForSingleObject(signal, (_, _) => lifetime.StopApplication(),
            null, Timeout.Infinite, executeOnlyOnce: true);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken stop)
    {
        waiting?.Unregister(null);
        signal?.Dispose();
        return Task.CompletedTask;
    }
}
