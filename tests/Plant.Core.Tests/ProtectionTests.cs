namespace Plant.Core.Tests;

public class ProtectionTests
{
    [Fact]
    public void AverageOfRemainingFiniteSensorsDoesNotOverflow()
    {
        var plc = new VirtualPlc();
        plc.Scan(double.NaN, -50, 3600, double.MaxValue, double.MaxValue);
        Assert.Equal(double.MaxValue, plc.Median);
    }

    [Fact]
    public void FailedPumpCannotBackUpAnotherPumpBetweenScans()
    {
        var plc = new VirtualPlc();
        Assert.Equal(0, plc.SwitchPump(false, 1));
        plc.PumpBFailed = true;
        Assert.False(plc.PumpB);
        Assert.Equal(2, plc.SwitchPump(true, 0));
        Assert.True(plc.PumpA);
    }

    [Fact]
    public void SparePumpDelayRequiresContinuousFailure()
    {
        var plc = new VirtualPlc { PumpAFailed = true };
        for (int i = 0; i < 19; i++) plc.Scan(0, -50, 3600);
        plc.PumpAFailed = false;
        plc.Scan(0, -50, 3600);
        plc.PumpAFailed = true;
        for (int i = 0; i < 19; i++) plc.Scan(0, -50, 3600);
        Assert.False(plc.PumpB);
        plc.Scan(0, -50, 3600);
        Assert.True(plc.PumpB);
    }

    [Fact]
    public void InvalidLevelStillAlarmsWhenTwoTransmittersFail()
    {
        var plc = new VirtualPlc();
        for (int i = 0; i < 49; i++) plc.Scan(double.NaN, -50, 3600, double.NaN, 0);
        Assert.Equal(Trip.InvalidSensor, plc.FirstOut);
        Assert.False(plc.Deviation);
        plc.Scan(double.NaN, -50, 3600, double.NaN, 0);
        Assert.True(plc.Deviation);
        plc.Scan(0, -50, 3600);
        Assert.False(plc.Deviation);
        Assert.Equal(Trip.InvalidSensor, plc.FirstOut);
    }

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

    // 水位三支中壞一支：不跳機，改由其餘兩支判斷，並發出偏差警報。
    [Fact]
    public void OneLevelSensorInvalid()
    {
        var plc = new VirtualPlc();
        for (int i = 0; i < 50; i++) plc.Scan(double.NaN, -50, 3600, 10, 20);
        Assert.False(plc.Tripped);
        Assert.True(plc.Deviation);
        Assert.Equal(15, plc.Median); // 剩兩支取平均
    }

    // 量測失效跳機後，備用泵邏輯仍要繼續運作，不能停在跳機前的狀態。
    [Fact]
    public void SparePumpStillStartsAfterInvalidSensorTrip()
    {
        var plc = new VirtualPlc { PumpAFailed = true, SteamMPa = double.NaN };
        for (int i = 0; i < 20; i++) plc.Scan(0, -50, 3600);
        Assert.Equal(Trip.InvalidSensor, plc.FirstOut);
        Assert.True(plc.PumpB);
    }

    // 只剩兩支時偏向安全：任一支越界持續 3 秒就跳機。
    [Fact]
    public void TwoSensorsLeftTripOnEither()
    {
        var plc = new VirtualPlc();
        for (int i = 0; i < 29; i++) plc.Scan(double.NaN, -50, 3600, -250, 0);
        Assert.False(plc.Tripped);
        plc.Scan(double.NaN, -50, 3600, -250, 0);
        Assert.Equal(Trip.LowLevel, plc.FirstOut);
    }

    // 三支都正常時仍是三取二，只有一支越界不跳機。
    [Fact]
    public void OneOfThreeLowDoesNotTrip()
    {
        var plc = new VirtualPlc();
        for (int i = 0; i < 100; i++) plc.Scan(-300, -50, 3600, 0, 0);
        Assert.False(plc.Tripped);
    }

    [Fact]
    public void TwoLevelSensorsInvalid()
    {
        var plc = new VirtualPlc();
        plc.Scan(double.NaN, -50, 3600, double.NaN, 0);
        Assert.Equal(Trip.InvalidSensor, plc.FirstOut);
    }

    // 主汽壓量測失效時，控制器要安全跳機，而不是讓程式丟出例外。
    [Fact]
    public void InvalidPressureTripsSafely()
    {
        var u = new UnitModel();
        u.Step(pressureNoiseMPa: double.NaN);
        for (int i = 0; i < 100; i++) u.Step();
        Assert.Equal(Trip.InvalidSensor, u.Plc.FirstOut);
        Assert.Equal(0, u.Fuel);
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
        // 只讓斷路器自己打開，跳機必須由控制器偵測後觸發。
        var u = new UnitModel();
        u.Plc.BreakerOpen = true;
        double peak = 0;
        for (int i = 0; i < 100; i++)
        {
            u.Step();
            peak = Math.Max(peak, u.Turbine.SpeedRpm);
            Assert.True(u.Turbine.SpeedRpm < 3960);
        }
        Assert.Equal(Trip.Breaker, u.Plc.FirstOut);
        Assert.True(peak > 3600);
        Assert.True(u.Turbine.SpeedRpm < peak);
        Assert.True(u.Turbine.ValvePercent < 0.01);
    }
}
