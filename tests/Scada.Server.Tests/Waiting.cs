namespace Scada.Server.Tests;

// 測試用時鐘，會記錄被讀取的次數。
// 寫稽核前一定會讀時間，因此可以確認程式真的執行到那裡，不必猜要等幾毫秒。
sealed class ObservedClock : TimeProvider
{
    int reads;
    public DateTimeOffset Now = DateTimeOffset.UtcNow;
    public int Reads => Volatile.Read(ref reads);

    public override DateTimeOffset GetUtcNow()
    {
        var now = Now;
        Interlocked.Increment(ref reads);
        return now;
    }

    public async Task WaitForReads(int count)
    {
        for (int i = 0; i < 1000 && Reads < count; i++) await Task.Delay(10);
        Assert.True(Reads >= count, "等待逾時");
    }
}

static class Waiting
{
    // 用獨立的執行緒執行。共用的執行緒不夠時，Task.Run 可能很久才開始。
    public static Task<T> OnThread<T>(Func<T> work) =>
        Task.Factory.StartNew(work, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
}
