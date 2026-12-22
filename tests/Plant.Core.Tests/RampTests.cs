namespace Plant.Core.Tests;

public class RampTests
{
    [Fact]
    public void LoadRampsUpAndDown()
    {
        var u = new UnitModel();
        Assert.True(u.SetLoad(30));
        for (int i = 0; i < 600; i++) u.Step();
        Assert.Equal(97, u.RampMW, 6);
        Assert.True(u.SetLoad(100));
        for (int i = 0; i < 600; i++) u.Step();
        Assert.Equal(100, u.RampMW, 6);
        Assert.InRange(u.Turbine.PowerMW, 99.9, 100.1);
        Assert.False(u.SetLoad(29.99));
        Assert.False(u.SetLoad(100.01));
    }

    [Fact]
    public void DisturbancesAreReproducible()
    {
        var a = new Simulation();
        var b = new Simulation();
        for (int i = 0; i < 100; i++)
        {
            a.Tick();
            b.Tick();
            Assert.Equal(a.LevelMm, b.LevelMm);
            Assert.Equal(a.PressureMPa, b.PressureMPa);
        }
        Assert.NotEqual(1, a.HeatRatio);
        Assert.NotEqual(a.Unit.Boiler.LevelMm, a.LevelMm);
    }

    // 確認擾動真的存在且大小合理，否則 T01、T02 會變得太容易。
    // 熱值 ±2% 經 5 秒平滑後，峰值應落在 0.2% 到 2% 之間。
    [Fact]
    public void DisturbancesHaveExpectedSize()
    {
        var sim = new Simulation();
        double heat = 0, levelMm = 0, pressureMPa = 0, heatStep = 0, previous = 1;
        for (int i = 0; i < 18000; i++)
        {
            sim.Tick();
            heat = Math.Max(heat, Math.Abs(sim.HeatRatio - 1));
            heatStep = Math.Max(heatStep, Math.Abs(sim.HeatRatio - previous));
            previous = sim.HeatRatio;
            levelMm = Math.Max(levelMm, Math.Abs(sim.LevelMm - sim.Unit.Boiler.LevelMm));
            pressureMPa = Math.Max(pressureMPa, Math.Abs(sim.PressureMPa - sim.Unit.Boiler.SteamMPa));
        }
        Assert.InRange(heat, 0.002, 0.02);
        // 每步最多走完差距的 1 − e^(−0.1/5)；差距最大為 ±2% 兩端之差 0.04。
        Assert.True(heatStep <= 0.04 * (1 - Math.Exp(-0.1 / 5)), $"熱值單步變化 {heatStep}");
        Assert.InRange(levelMm, 0.9, 1.0);
        Assert.InRange(pressureMPa, 0.0045, 0.005);
    }
}
