namespace Plant.Core.Tests;

public class TripMatrixTests
{
    [Theory]
    [InlineData(Trip.HighLevel,30)]
    [InlineData(Trip.LowLevel,30)]
    [InlineData(Trip.FurnaceHigh,20)]
    [InlineData(Trip.FurnaceLow,20)]
    [InlineData(Trip.FlameLost,20)]
    [InlineData(Trip.ForcedFan,10)]
    [InlineData(Trip.InducedFan,10)]
    [InlineData(Trip.GasLow,20)]
    [InlineData(Trip.Overspeed,1)]
    [InlineData(Trip.OilLow,10)]
    [InlineData(Trip.Vibration,20)]
    [InlineData(Trip.Generator,1)]
    [InlineData(Trip.Breaker,1)]
    [InlineData(Trip.InvalidSensor,1)]
    public void LatchAtBoundary(Trip cause, int ticks)
    {
        var p = new VirtualPlc();
        double level = 0, furnace = -50, rpm = 3600;
        switch (cause)
        {
            case Trip.HighLevel: level = 250; break;
            case Trip.LowLevel: level = -250; break;
            case Trip.FurnaceHigh: furnace = 2500; break;
            case Trip.FurnaceLow: furnace = -2500; break;
            case Trip.FlameLost: p.Flame = false; break;
            case Trip.ForcedFan: p.ForcedFan = false; break;
            case Trip.InducedFan: p.InducedFan = false; break;
            case Trip.GasLow: p.GasKPa = 100; break;
            case Trip.Overspeed: rpm = 3960; break;
            case Trip.OilLow: p.OilMPa = 0.05; Assert.True(p.BackupOil); break;
            case Trip.Vibration: p.VibrationUm = 250; break;
            case Trip.Generator: p.GeneratorFault = true; break;
            case Trip.Breaker: p.BreakerOpen = true; break;
            case Trip.InvalidSensor: level = double.NaN; break;
        }
        for (int i = 1; i < ticks; i++) p.Scan(level, furnace, rpm, level, 0);
        Assert.False(p.Tripped);
        p.Scan(level, furnace, rpm, level, 0);
        p.Scan(0,-50,3600);
        Assert.Equal(cause,p.FirstOut);
    }

    // 比定值差一點點、持續 10 秒，都不能跳機。
    // 上面的測試確認「到定值會跳」，這裡確認「還沒到不會跳」；兩者一起才能鎖住定值。
    [Theory]
    [InlineData(Trip.LowLevel, -249.9)]
    [InlineData(Trip.HighLevel, 249.9)]
    [InlineData(Trip.FurnaceHigh, 2499)]
    [InlineData(Trip.FurnaceLow, -2499)]
    [InlineData(Trip.GasLow, 100.1)]
    [InlineData(Trip.Overspeed, 3959)]
    [InlineData(Trip.CondenserHigh, 24.9)]
    [InlineData(Trip.OilLow, 0.051)]
    [InlineData(Trip.Vibration, 249.9)]
    public void NoTripJustInside(Trip cause, double value)
    {
        var p = new VirtualPlc();
        double level = 0, furnace = -50, rpm = 3600;
        switch (cause)
        {
            case Trip.LowLevel: case Trip.HighLevel: level = value; break;
            case Trip.FurnaceHigh: case Trip.FurnaceLow: furnace = value; break;
            case Trip.GasLow: p.GasKPa = value; break;
            case Trip.Overspeed: rpm = value; break;
            case Trip.CondenserHigh: p.CondenserKPa = value; break;
            case Trip.OilLow: p.OilMPa = value; break;
            case Trip.Vibration: p.VibrationUm = value; break;
        }
        for (int i = 0; i < 10 * SimulationClock.StepsPerSecond; i++) p.Scan(level, furnace, rpm);
        Assert.False(p.Tripped, $"{cause} 在 {value} 就跳機");
    }

    // 控制迴路文件：油壓低於 0.08 MPa 時備用油泵立即啟動。
    [Theory]
    [InlineData(0.0799, true)]
    [InlineData(0.08, false)]
    public void BackupOilPumpThreshold(double oilMPa, bool running)
    {
        var p = new VirtualPlc { OilMPa = oilMPa };
        Assert.Equal(running, p.BackupOil);
    }

    // 警報表：任一支傳送器與中值差超過 50 mm，持續 5 秒才發偏差警報。
    // 傳送器 B、C 讀 0，A 讀 aMm，中值為 0。
    [Theory]
    [InlineData(50.0, false)]
    [InlineData(50.1, true)]
    public void DeviationThreshold(double aMm, bool alarm)
    {
        var p = new VirtualPlc();
        for (int i = 0; i < 5 * SimulationClock.StepsPerSecond; i++) p.Scan(aMm, -50, 3600, 0, 0);
        Assert.Equal(alarm, p.Deviation);
    }

    // 偏差中途恢復一次，計時必須歸零，重新累計滿 5 秒。
    [Fact]
    public void DeviationTimerRestartsAfterRecovery()
    {
        var p = new VirtualPlc();
        for (int i = 0; i < 49; i++) p.Scan(60, -50, 3600, 0, 0);
        p.Scan(0, -50, 3600, 0, 0);
        for (int i = 0; i < 49; i++) p.Scan(60, -50, 3600, 0, 0);
        Assert.False(p.Deviation);
        p.Scan(60, -50, 3600, 0, 0);
        Assert.True(p.Deviation);
    }
}
