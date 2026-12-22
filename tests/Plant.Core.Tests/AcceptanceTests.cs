namespace Plant.Core.Tests;

public class AcceptanceTests
{
    [Theory]
    [InlineData(100, 1800, 20, 0.1)]
    [InlineData(70, 660, 50, 0.3)]
    public void T01_T02(int target, int seconds, int levelLimit, double pressureLimit)
    {
        var sim = new Simulation();
        var unit = sim.Unit;
        Assert.True(unit.SetLoad(target));
        for (int i = 1; i <= seconds * 10; i++)
        {
            sim.Tick();
            Assert.InRange(Math.Abs(sim.LevelMm), 0, levelLimit);
            Assert.InRange(Math.Abs(sim.PressureMPa - 10), 0, pressureLimit);
            Assert.InRange(unit.Turbine.PowerMW, Math.Max(target, 100 - i * 0.005) - 0.1,
                Math.Max(target, 100 - i * 0.005) + 0.1);
            Assert.True(unit.Boiler.TemperatureC is > 510 and < 548);
            Assert.True(Math.Abs(unit.Boiler.FurnacePa) < 1000);
            Assert.True(unit.Boiler.OxygenPercent > 1.2);
            Assert.False(unit.Plc.Tripped, $"第 {i} 步跳機：{unit.Plc.FirstOut}");
            Assert.False(unit.Plc.Deviation, $"第 {i} 步出現水位偏差警報");
        }
    }
}
