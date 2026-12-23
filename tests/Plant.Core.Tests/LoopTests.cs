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

    // 執行機構的實際動作與指令不同，等於持續干擾。
    // 沒有 PI 修正時偏差不會消失，因此能證明迴路真的有作用。
    // 噴水偏多 0.3、引風偏多 0.02、送風偏少 3%（皆以滿載值為 1）。
    // 不修正時的偏差：汽溫 −40 × 0.3 = −12 °C，爐壓 −2000 × 0.02 = −40 Pa，含氧 2.5 → 1.93 %。
    [Theory]
    [InlineData("汽溫", 0.3, 0, 1, 2, 0.5)]
    [InlineData("爐壓", 0, 0.02, 1, 5, 3)]
    [InlineData("含氧", 0, 0, 0.97, 0.1, 0.05)]
    public void PiRemovesPersistentDisturbance(string loop, double extraSpray, double extraDraft,
        double airFactor, double minimumPeak, double tolerance)
    {
        var unit = new UnitModel { SprayBias = extraSpray, DraftBias = extraDraft, AirScale = airFactor };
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

    // 汽壓迴路有負載前饋：降載時燃料跟著目標負載減少，不必等汽壓升高才修正。
    // 沒有前饋時偏差約 0.25 MPa，有前饋約 0.08 MPa；標準取 T02 上限 0.3 MPa 的一半。
    // 爐壓迴路有送風量前饋：送風減少時引風同步減少，爐壓幾乎不動；沒有前饋時偏差上千 Pa。
    [Fact]
    public void FeedForwardHoldsPressureAndDraftDuringRamp()
    {
        var unit = new UnitModel();
        Assert.True(unit.SetLoad(70));
        double pressure = 0, furnace = 0;
        for (int i = 0; i < 9000; i++)
        {
            unit.Step();
            pressure = Math.Max(pressure, Math.Abs(unit.Boiler.SteamMPa - 10));
            furnace = Math.Max(furnace, Math.Abs(unit.Boiler.FurnacePa + 50));
        }
        Assert.True(pressure < 0.15, $"汽壓最大偏差 {pressure}");
        Assert.True(furnace < 50, $"爐壓最大偏差 {furnace}");
    }

    // 燃氣熱值只有 82% 且含氧量設 5.0 % 時，燃料與送風都接近上限，
    // 引風機仍要有足夠的調整空間把爐壓拉回 −50 Pa。
    [Fact]
    public void DraftFanCoversHighestAirFlow()
    {
        var unit = new UnitModel();
        Assert.True(unit.SetOxygen(5.0));
        for (int i = 0; i < 12000; i++) unit.Step(heatingValue: 0.82);
        Assert.True(unit.Air > 1.4, $"送風 {unit.Air}，未測到高送風量");
        Assert.Equal(-50, unit.Boiler.FurnacePa, 0);
    }

    // 熱值是模型輸入而不是量測值，無效代表程式有錯，要立即報錯而不是算出 NaN。
    [Theory]
    [InlineData(double.NaN)]
    [InlineData(0)]
    public void RejectsInvalidHeatingValue(double heatingValue)
    {
        var unit = new UnitModel();
        Assert.Throws<ArgumentOutOfRangeException>(() => unit.Step(heatingValue: heatingValue));
    }

    // 執行機構偏差無效時，要在指定當下報錯並保留舊值，模型仍可繼續運算。
    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    [InlineData(-1.6)] // 低於三者的下限
    [InlineData(2.1)]  // 高於三者的上限
    public void RejectsInvalidActuatorBias(double invalid)
    {
        var unit = new UnitModel { SprayBias = 0.3, DraftBias = 0.02, AirScale = 0.97 };
        Assert.Throws<ArgumentOutOfRangeException>(() => unit.SprayBias = invalid);
        Assert.Throws<ArgumentOutOfRangeException>(() => unit.DraftBias = invalid);
        Assert.Throws<ArgumentOutOfRangeException>(() => unit.AirScale = invalid);
        Assert.Equal(0.3, unit.SprayBias);
        Assert.Equal(0.02, unit.DraftBias);
        Assert.Equal(0.97, unit.AirScale);
        unit.Step();
        Assert.Equal(1, unit.Clock.Steps);
    }

    // 上下限本身可用，且模型以極端值運算仍是有限值。送風倍率不可為負。
    [Theory]
    [InlineData(-1, -1.5, 0)]
    [InlineData(1, 1.5, 2)]
    public void AcceptsActuatorBiasLimits(double spray, double draft, double air)
    {
        var unit = new UnitModel { SprayBias = spray, DraftBias = draft, AirScale = air };
        for (int i = 0; i < 1000; i++) unit.Step();
        Assert.True(double.IsFinite(unit.Boiler.TemperatureC));
        Assert.True(double.IsFinite(unit.Boiler.FurnacePa));
        Assert.True(double.IsFinite(unit.Boiler.OxygenPercent));
        Assert.Throws<ArgumentOutOfRangeException>(() => unit.AirScale = -0.01);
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
