namespace Plant.Core.Tests;

public class ClockTests
{
    [Fact]
    public void TenStepsTakeOneSecond()
    {
        var clock = new SimulationClock();
        Assert.Equal(0, clock.Seconds);
        clock.Advance();
        Assert.Equal(0.1, clock.Seconds);
        for (int i = 1; i < 10; i++)
            clock.Advance();
        Assert.Equal(1, clock.Seconds);
    }
}
