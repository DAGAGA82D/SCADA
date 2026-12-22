using Scada.Server.Access;
using Shared;

namespace Scada.Server.Tests;

public class FreshnessTests
{
    [Fact]
    public void DoNotServeOldReadingsAfterThreeSeconds()
    {
        var now = DateTimeOffset.UtcNow;
        var state = new LiveState();
        Assert.Null(state.Fresh(now));
        var sample = new Snapshot(now, []);
        state.Latest = sample;
        Assert.Same(sample, state.Fresh(now.AddMilliseconds(2999)));
        Assert.Null(state.Fresh(now.AddSeconds(3)));
    }
}
