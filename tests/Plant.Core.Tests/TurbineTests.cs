namespace Plant.Core.Tests;

public class TurbineTests
{
    [Fact]
    public void LoadRejection()
    {
        var turbine = new Turbine();
        turbine.Step(10, 82, true);
        Assert.Equal(100, turbine.PowerMW);
        turbine.Step(10, 0, false);
        Assert.True(turbine.SpeedRpm > 3600);
        Assert.Equal(0, turbine.PowerMW);
        turbine.Step(-1, 0, false);
        Assert.Equal(0, turbine.SteamKgS);
    }

    // 慣性常數 5 秒：滿載蒸汽每秒使轉速上升 3600 ÷ (2 × 5) = 360 rpm。
    [Fact]
    public void InertiaSetsAcceleration()
    {
        var turbine = new Turbine();
        for (int i = 0; i < 10; i++) turbine.Step(10, 82, false);
        Assert.Equal(3960, turbine.SpeedRpm, 6);
    }
}
