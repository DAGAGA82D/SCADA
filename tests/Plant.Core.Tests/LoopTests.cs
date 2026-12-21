namespace Plant.Core.Tests;

public class LoopTests
{
    [Fact]
    public void ClosedLoopRecovery()
    {
        var unit = new UnitModel();
        Assert.False(unit.SetLoad(double.NaN));
        Assert.False(unit.SetLoad(1110));
        Assert.Equal(100, unit.TargetMW);
        Assert.True(unit.SetLoad(95));
        for (int i = 0; i < 50; i++)
            unit.Boiler.Step(110, 90, 0.9, 1.1, 1.0, 1);
        Assert.True(unit.Boiler.FurnacePa > 0);
        for (int i = 0; i < 10000; i++) unit.Step();
        Assert.Equal(95, unit.Turbine.PowerMW, 1);
        Assert.Equal(0, unit.Boiler.LevelMm, 1);
        Assert.Equal(10, unit.Boiler.SteamMPa, 2);
        Assert.Equal(540, unit.Boiler.TemperatureC, 1);
        Assert.Equal(-50, unit.Boiler.FurnacePa, 1);
        Assert.Equal(2.5, unit.Boiler.OxygenPercent, 1);
    }

    // 每步多算一次「執行機構有偏差」的鍋爐，等於持續干擾。
    // 沒有 PI 修正時偏差不會消失，因此能證明迴路真的有作用。
    // 噴水偏多 0.5、引風偏多 0.02、送風偏少 3%（皆以滿載值為 1）。
    [Theory]
    [InlineData("汽溫", 0.5, 0, 1, 2, 0.5)]
    [InlineData("爐壓", 0, 0.02, 1, 10, 3)]
    [InlineData("含氧", 0, 0, 0.97, 0.1, 0.05)]
    public void PiRemovesPersistentDisturbance(string loop, double extraSpray, double extraDraft,
        double airFactor, double minimumPeak, double tolerance)
    {
        var unit = new UnitModel();
        double Error() => loop switch
        {
            "汽溫" => unit.Boiler.TemperatureC - 540,
            "爐壓" => unit.Boiler.FurnacePa + 50,
            _ => unit.Boiler.OxygenPercent - 2.5
        };
        double peak = 0;
        for (int i = 0; i < 6000; i++)
        {
            unit.Step();
            double air = unit.Air * airFactor;
            unit.Boiler.Step(unit.Turbine.SteamKgS, unit.FeedKgS, unit.Fuel, air,
                air + extraDraft, 0.5 + extraSpray);
            peak = Math.Max(peak, Math.Abs(Error()));
        }
        Assert.True(peak > minimumPeak, $"{loop}的擾動太小，峰值只有 {peak}");
        Assert.InRange(Error(), -tolerance, tolerance);
    }

    // 汽壓讀值突然偏低會要求加燃料，偏高則要求減燃料。兩種情況都必須風多於燃料。
    [Theory]
    [InlineData(-1)]
    [InlineData(1)]
    public void CrossLimitKeepsExcessAir(double pressureErrorMPa)
    {
        var unit = new UnitModel();
        double largestExcess = 0;
        for (int i = 0; i < 20; i++)
        {
            unit.Step(pressureNoiseMPa: pressureErrorMPa);
            Assert.True(unit.Air >= unit.Fuel);
            largestExcess = Math.Max(largestExcess, unit.Air - unit.Fuel);
        }
        Assert.Equal(-Math.Sign(pressureErrorMPa), Math.Sign(unit.Fuel - 1));
        Assert.True(largestExcess > 0.03, $"風量最多只領先 {largestExcess}");
    }

    // 有蒸汽流量前饋時，給水跟著蒸汽變化，不必等水位偏離才修正。
    [Fact]
    public void SteamFeedForwardHoldsLevelDuringRamp()
    {
        var unit = new UnitModel();
        Assert.True(unit.SetLoad(70));
        for (int i = 0; i < 6000; i++)
        {
            unit.Step();
            Assert.InRange(unit.Boiler.LevelMm, -2, 2);
        }
    }

    // 水位讀值偏低 10 mm 時，給水需求增加 0.6 × 10 = 6 kg/s，未達泵的上限 125 kg/s。
    // 單靠給水泵的 1 秒延遲，0.5 秒只能完成 39%；內迴路應更快。
    [Fact]
    public void FeedInnerLoopSpeedsUpResponse()
    {
        var unit = new UnitModel();
        for (int i = 0; i < 5; i++) unit.Step(levelNoiseMm: -10);
        Assert.InRange(unit.FeedKgS - 100, 6 * 0.45, 6);
    }

    // 5% 調速率：轉速高 5%（3780 rpm）等於少要 100 MW。
    // 解聯使功率為 0，負載偏差 +100 MW 正好被抵銷，汽門應留在 82%。
    [Fact]
    public void DroopOffsetsFullLoadAtFivePercentOverspeed()
    {
        var unit = new UnitModel();
        for (int i = 0; i < 5; i++) unit.Turbine.Step(10, 82, false);
        Assert.Equal(3780, unit.Turbine.SpeedRpm, 6);
        Assert.Equal(0, unit.Turbine.PowerMW);
        unit.Step();
        Assert.Equal(82, unit.Turbine.ValvePercent, 6);
    }
}
