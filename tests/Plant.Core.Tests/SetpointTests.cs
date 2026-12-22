namespace Plant.Core.Tests;

// 設定值範圍依點位表，單位為工程值。暫存器倍率換算由 Modbus 區塊負責，另有測試。
public class SetpointTests
{
    // 上下限本身接受，超出一點點或無效數字就拒絕，而且拒絕後設定值不變。
    [Theory]
    [InlineData("水位", -50, 50, 0.1)]
    [InlineData("汽壓", 8.0, 10.2, 0.01)]
    [InlineData("汽溫", 520, 542, 0.1)]
    [InlineData("含氧", 1.5, 5.0, 0.01)]
    [InlineData("負載", 30, 100, 0.1)]
    public void SetpointRange(string name, double min, double max, double step)
    {
        var u = new UnitModel();
        Func<double, bool> set = name switch
        {
            "水位" => u.SetLevel, "汽壓" => u.SetPressure, "汽溫" => u.SetTemperature,
            "含氧" => u.SetOxygen, _ => u.SetLoad
        };
        Func<double> read = name switch
        {
            "水位" => () => u.LevelSetpointMm, "汽壓" => () => u.PressureSetpointMPa,
            "汽溫" => () => u.TemperatureSetpointC, "含氧" => () => u.OxygenSetpointPercent,
            _ => () => u.TargetMW
        };
        double original = read();
        Assert.False(set(min - step));
        Assert.False(set(max + step));
        Assert.False(set(double.NaN));
        Assert.Equal(original, read());
        Assert.True(set(min));
        Assert.Equal(min, read());
        Assert.True(set(max));
        Assert.Equal(max, read());
    }

    // 設定值不只要存起來，控制迴路也要真的追上它。含氧量的上下限都要測，確認調整幅度足夠。
    [Theory]
    [InlineData("水位", 30.0, 1.0)]
    [InlineData("汽壓", 9.0, 0.05)]
    [InlineData("汽溫", 530.0, 1.0)]
    [InlineData("含氧", 1.5, 0.05)]
    [InlineData("含氧", 5.0, 0.05)]
    public void LoopFollowsNewSetpoint(string name, double target, double tolerance)
    {
        var u = new UnitModel();
        bool accepted = name switch
        {
            "水位" => u.SetLevel(target), "汽壓" => u.SetPressure(target),
            "汽溫" => u.SetTemperature(target), _ => u.SetOxygen(target)
        };
        Assert.True(accepted);
        for (int i = 0; i < 1200 * SimulationClock.StepsPerSecond; i++) u.Step();
        double actual = name switch
        {
            "水位" => u.Boiler.LevelMm, "汽壓" => u.Boiler.SteamMPa,
            "汽溫" => u.Boiler.TemperatureC, _ => u.Boiler.OxygenPercent
        };
        Assert.InRange(actual, target - tolerance, target + tolerance);
        Assert.False(u.Plc.Tripped);
    }
}
