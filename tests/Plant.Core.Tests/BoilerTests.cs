namespace Plant.Core.Tests;

public class BoilerTests
{
    [Fact]
    public void StableThenSwellsAndFalls()
    {
        var b = new Boiler();
        for (int i = 0; i < 18000; i++) b.Step(100, 100);
        Assert.Equal(10, b.SteamMPa);
        Assert.Equal(0, b.LevelMm);
        Assert.Equal(540, b.TemperatureC);
        Assert.Equal(-50, b.FurnacePa);
        for (int i = 0; i < 40; i++) b.Step(110, 100);
        Assert.True(b.LevelMm > 0 && b.DrumMPa < 11);
        for (int i = 0; i < 200; i++) b.Step(110, 100);
        Assert.True(b.LevelMm < 0);
    }

    // 蒸汽 110、給水 110，存水量不變，熱量不平衡固定為 1 − 1.1 = −0.1。
    // 汽泡膨脹：−150 × −0.1 = +15 mm，延遲 4 秒，4 秒後走完 63%。
    // 汽溫：540 + 60 × −0.1 = 534 °C，延遲 15 秒，15 秒後走完 63%。
    [Fact]
    public void SwellAndTemperatureTimeConstants()
    {
        var b = new Boiler();
        for (int i = 0; i < 40; i++) b.Step(110, 110);
        Assert.Equal(15 * (1 - Math.Exp(-1)), b.LevelMm, 3);
        for (int i = 40; i < 150; i++) b.Step(110, 110);
        Assert.Equal(540 - 6 * (1 - Math.Exp(-1)), b.TemperatureC, 3);
    }

    // 噴水每多 0.1，汽溫目標降 4 °C。
    [Fact]
    public void SprayLowersTemperature()
    {
        var b = new Boiler();
        for (int i = 0; i < 3000; i++) b.Step(100, 100, spray: 1);
        Assert.Equal(520, b.TemperatureC, 3);
    }

    // 送風比引風多 0.02（以滿載值為 1）：爐壓 = −50 + 2000 × 0.02 = −10 Pa。
    [Fact]
    public void FurnacePressureFollowsAirDraftDifference()
    {
        var b = new Boiler();
        for (int i = 0; i < 300; i++) b.Step(100, 100, air: 1.02, draft: 1);
        Assert.Equal(-10, b.FurnacePa, 3);
    }

    // 跳機後燃料與送風都為 0，含氧量計算不能除以零而算出 NaN。
    [Fact]
    public void NoFuelNoAirGivesAirOxygen()
    {
        var b = new Boiler();
        for (int i = 0; i < 600; i++) b.Step(0, 0, fuel: 0, air: 0, draft: 0);
        Assert.Equal(21, b.OxygenPercent, 3);
    }

    // 控制設計文件估算：滿載失去給水，約 27 秒降到 -250 mm。
    [Fact]
    public void LosingFeedwaterReachesTripLevelInAbout27Seconds()
    {
        var b = new Boiler();
        int steps = 0;
        while (b.LevelMm > -250 && steps < 1000)
        {
            b.Step(100, 0);
            steps++;
        }
        Assert.InRange(steps * Dynamics.Dt, 26.5, 27.5);
    }

    // 燃料減 10%，25 秒後熱量只反映 63%。
    // 手算壓降 = 280 MW × 0.1 ÷ 2000 MJ/MPa × 25 秒 × e^-1 ≈ 0.129 MPa。
    [Fact]
    public void FuelChangeReachesDrumPressureSlowly()
    {
        var b = new Boiler();
        for (int i = 0; i < 250; i++) b.Step(100, 100, 0.9);
        Assert.InRange(11 - b.DrumMPa, 0.127, 0.131);
    }

    // 壓降與流量平方成正比：滿載 1.0 MPa，半載 0.25 MPa。
    [Theory]
    [InlineData(100, 1.0)]
    [InlineData(50, 0.25)]
    public void PressureDropFollowsFlowSquared(double steamKgS, double expectedMPa)
    {
        var b = new Boiler();
        b.Step(steamKgS, steamKgS);
        Assert.Equal(expectedMPa, b.DrumMPa - b.SteamMPa, 6);
    }
}
