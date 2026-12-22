using Microsoft.AspNetCore.SignalR;
using Shared;

namespace Scada.Server.Access;

public sealed class LiveHub : Hub { }

public sealed class LiveState
{
    // 完整收集後一次替換，HTTP 用戶端不會讀到只更新一半的陣列。
    public volatile Snapshot? Latest;
    public volatile bool StorageAvailable;

    public Snapshot? Fresh(DateTimeOffset now) =>
        Latest is { } sample && now - sample.Timestamp < TimeSpan.FromSeconds(3) ? sample : null;
}
