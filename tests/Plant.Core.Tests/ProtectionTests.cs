namespace Plant.Core.Tests;

public class ProtectionTests
{
    [Fact]
    public void T03_SparePump()
    {
        var u = new UnitModel();
        u.Plc.PumpAFailed = true;
        for (int i = 0; i < 30; i++) u.Step();
        Assert.True(u.Plc.PumpB);
        for (int i = 0; i < 3000; i++) u.Step();
        Assert.False(u.Plc.Tripped);
    }

    [Fact]
    public void T04_LossOfFeed()
    {
        var u = new UnitModel();
        u.Plc.PumpAFailed = u.Plc.PumpBFailed = true;
        for (int i = 0; i < 350; i++) u.Step();
        Assert.Equal(Trip.LowLevel, u.Plc.FirstOut);
        Assert.Equal(0, u.Fuel);
        Assert.Equal(0, u.Turbine.PowerMW);
        Assert.True(u.Turbine.ValvePercent < 1);
    }

    [Fact]
    public void T05_Frozen()
    {
        var plc = new VirtualPlc { FreezeA = true };
        for (int i = 0; i < 49; i++) plc.Scan(60, -50, 3600);
        Assert.False(plc.Deviation);
        plc.Scan(60, -50, 3600);
        Assert.Equal(60, plc.Median);
        Assert.True(plc.Deviation);
        Assert.False(plc.Tripped);
    }

    [Fact]
    public void T06_Vacuum()
    {
        var plc = new VirtualPlc();
        for (int i = 6; i <= 25; i++)
        {
            plc.CondenserKPa = i;
            plc.Scan(0, -50, 3600);
            Assert.Equal(i >= 12, plc.VacuumAlarm);
        }
        plc.CondenserKPa = 24;
        plc.Scan(0, -50, 3600);
        plc.CondenserKPa = 25;
        for (int i = 0; i < 19; i++) plc.Scan(0, -50, 3600);
        Assert.False(plc.Tripped);
        plc.Scan(0, -50, 3600);
        plc.Latch(Trip.ManualFuel);
        Assert.Equal(Trip.CondenserHigh, plc.FirstOut);
    }

    [Fact]
    public void T07_Rejection()
    {
        var u = new UnitModel();
        u.Plc.Latch(Trip.Breaker);
        double peak = 0;
        for (int i = 0; i < 100; i++)
        {
            u.Step();
            peak = Math.Max(peak, u.Turbine.SpeedRpm);
            Assert.True(u.Turbine.SpeedRpm < 3960);
        }
        Assert.True(peak > 3600);
        Assert.True(u.Turbine.SpeedRpm < peak);
        Assert.True(u.Turbine.ValvePercent < 0.01);
    }
}
