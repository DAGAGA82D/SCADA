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
