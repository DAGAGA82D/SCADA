using Microsoft.AspNetCore.SignalR;
using Shared;

namespace Scada.Server.Access;

public sealed class LiveHub : Hub { }

public sealed class LiveState
{
    // 完整收集後一次替換，HTTP 用戶端不會讀到只更新一半的陣列。
    public volatile Snapshot? Latest;
    public volatile bool StorageAvailable;

    public Snapshot? Fresh(DateTimeOffset now)
    {
        // 系統時間若往回調，未來的採集時間不能用來證明讀值仍有效。
        var sample = Latest;
        if (sample == null) return null;
        var age = now - sample.Timestamp;
        return age >= TimeSpan.Zero && age < TimeSpan.FromSeconds(3) ? sample : null;
    }
}
