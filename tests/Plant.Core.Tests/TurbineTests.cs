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

    // 調速汽門延遲 0.3 秒：0.3 秒後走完 63%。開度指令超過 100% 時以 100% 為上限。
    [Fact]
    public void ValveLagAndLimit()
    {
        var turbine = new Turbine();
        for (int i = 0; i < 3; i++) turbine.Step(10, 0, true);
        Assert.Equal(82 * Math.Exp(-1), turbine.ValvePercent, 6);
        for (int i = 0; i < 100; i++) turbine.Step(10, 150, true);
        Assert.InRange(turbine.ValvePercent, 99.99, 100);
    }

    // 展示假設：完全無蒸汽時，轉速按 300 秒時間常數衰減，30 秒後約剩 e^-0.1。
    [Fact]
    public void CoastDownTimeConstant()
    {
        var turbine = new Turbine();
        for (int i = 0; i < 100; i++) turbine.Step(10, 0, true); // 併網時先關閉汽門，轉速維持 3600
        for (int i = 0; i < 300; i++) turbine.Step(10, 0, false);
        Assert.Equal(3600 * Math.Exp(-0.1), turbine.SpeedRpm, 0);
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
