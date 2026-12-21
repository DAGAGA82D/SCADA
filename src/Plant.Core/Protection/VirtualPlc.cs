namespace Plant.Core;

public enum Trip
{
    None, LowLevel, HighLevel, FurnaceHigh, FurnaceLow, FlameLost, ForcedFan,
    InducedFan, GasLow, Overspeed, CondenserHigh, OilLow, Vibration,
    Generator, ManualFuel, ManualTurbine, Breaker, InvalidSensor
}

public sealed class VirtualPlc
{
    public bool PumpAFailed, PumpBFailed, FreezeA, GeneratorFault;
    public bool Flame = true, ForcedFan = true, InducedFan = true;
    public double CondenserKPa = 6, OilMPa = 0.12, GasKPa = 200, VibrationUm = 45;
    public bool PumpB { get; private set; }
    public bool BackupOil => OilMPa < 0.08;
    public bool Deviation { get; private set; }
    public Trip FirstOut { get; private set; }
    public bool Tripped => FirstOut != Trip.None;
    public double SensorA { get; private set; }
    public double Median { get; private set; }
    public bool VacuumAlarm => CondenserKPa >= 12;

    readonly Dictionary<Trip, int> timers = new();
    int pumpTicks, deviationTicks;
    public void Latch(Trip cause)
    {
        if (!Tripped) FirstOut = cause;
    }

    void Check(Trip cause, bool active, int seconds = 0)
    {
        // 每個原因獨立計時，訊號恢復就歸零。
        timers[cause] = active ? timers.GetValueOrDefault(cause) + 1 : 0;
        if (active && timers[cause] >= seconds * SimulationClock.StepsPerSecond) Latch(cause);
    }

    public void Scan(double level, double furnacePa, double rpm, double? sensorB = null, double? sensorC = null)
    {
        if (!FreezeA) SensorA = level;
        double b = sensorB ?? level, c = sensorC ?? level;
        if (!double.IsFinite(SensorA) || !double.IsFinite(b) || !double.IsFinite(c)
            || !double.IsFinite(furnacePa) || !double.IsFinite(rpm) || !double.IsFinite(GasKPa)
            || !double.IsFinite(CondenserKPa) || !double.IsFinite(OilMPa) || !double.IsFinite(VibrationUm))
        {
            Latch(Trip.InvalidSensor);
            return;
        }

        // 三取二：中值越界代表至少兩支傳送器在同一側越界。
        Median = Math.Clamp(SensorA, Math.Min(b, c), Math.Max(b, c));
        bool mismatch = Math.Abs(SensorA - Median) > 50 || Math.Abs(b - Median) > 50 || Math.Abs(c - Median) > 50;
        deviationTicks = mismatch ? deviationTicks + 1 : 0;
        Deviation = deviationTicks >= 5 * SimulationClock.StepsPerSecond;
        pumpTicks = PumpAFailed ? pumpTicks + 1 : 0;
        PumpB = pumpTicks >= 2 * SimulationClock.StepsPerSecond && !PumpBFailed;

        Check(Trip.LowLevel, Median <= -250, 3);
        Check(Trip.HighLevel, Median >= 250, 3);
        Check(Trip.FurnaceHigh, furnacePa >= 2500, 2);
        Check(Trip.FurnaceLow, furnacePa <= -2500, 2);
        Check(Trip.FlameLost, !Flame, 2);
        Check(Trip.ForcedFan, !ForcedFan, 1);
        Check(Trip.InducedFan, !InducedFan, 1);
        Check(Trip.GasLow, GasKPa <= 100, 2);
        Check(Trip.Overspeed, rpm >= 3960);
        Check(Trip.CondenserHigh, CondenserKPa >= 25, 2);
        Check(Trip.OilLow, OilMPa <= 0.05, 1);
        Check(Trip.Vibration, VibrationUm >= 250, 2);
        Check(Trip.Generator, GeneratorFault);
    }
}
