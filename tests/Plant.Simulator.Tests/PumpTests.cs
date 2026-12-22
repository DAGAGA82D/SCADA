public class PumpTests
{
    [Fact]
    public void ControllerInterlocksLastRunningPump()
    {
        var scenario = new Scenario();
        var plc = scenario.Sim.Unit.Plc;
        Assert.Equal(2, scenario.Execute(1,30,0));
        Assert.Equal(1, scenario.Execute(1,31,2));
        Assert.Equal(0, scenario.Execute(1,31,1));
        Assert.Equal(0, scenario.Execute(1,30,0));
        for (int i=0;i<100;i++) scenario.Tick();
        Assert.False(plc.PumpA);
        Assert.True(plc.PumpB);
        Assert.Equal(2, scenario.Execute(1,31,0));
        Assert.True(scenario.Sim.Unit.FeedKgS > 90);
        Assert.Equal(0, scenario.Execute(1,30,1));
        Assert.Equal(0, scenario.Execute(1,31,0));
        Assert.True(plc.PumpA);
    }
}
