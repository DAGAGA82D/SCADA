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
            case Trip.InvalidSensor: level = double.NaN; break;
        }
        for (int i = 1; i < ticks; i++) p.Scan(level, furnace, rpm, level, 0);
        Assert.False(p.Tripped);
        p.Scan(level, furnace, rpm, level, 0);
        p.Scan(0,-50,3600);
        Assert.Equal(cause,p.FirstOut);
    }
}
