namespace Plant.Core;

public enum Trip
{
    None, LowLevel, HighLevel, FurnaceHigh, FurnaceLow, FlameLost, ForcedFan,
    InducedFan, GasLow, Overspeed, CondenserHigh, OilLow, Vibration,
    Generator, ManualFuel, ManualTurbine, Breaker, InvalidSensor, ManualBreaker
}

public sealed class VirtualPlc
{
    public bool PumpAFailed, PumpBFailed, FreezeA, GeneratorFault, BreakerOpen;
    public bool Flame = true, ForcedFan = true, InducedFan = true;
    public double CondenserKPa = 6, OilMPa = 0.12, GasKPa = 200, VibrationUm = 45;
    // 主汽壓量測輸入（含雜訊），以及最後一次有效的讀值，供汽壓控制使用。
    public double SteamMPa = 10;
    public double ValidSteamMPa { get; private set; } = 10;
    bool stopA, runB;
    public bool PumpA => !PumpAFailed && !stopA;
    // 兩次掃描之間也可能收到故障與停泵指令，連鎖必須看到最新故障狀態。
    const int BackupDelayTicks = 2 * SimulationClock.StepsPerSecond;
    public bool PumpB => !PumpBFailed && (runB || pumpTicks >= BackupDelayTicks);
    public int SwitchPump(bool isA, short value)
    {
        if (value is not (0 or 1)) return 1;
        bool start = value == 1;
        if (Tripped || (start && (isA ? PumpAFailed : PumpBFailed))) return 2;
        if (!start && !(isA ? PumpB : PumpA)) return 2;
        if (isA) stopA = !start;
        else runB = start;
        return 0;
    }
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
        // 備用泵只看泵的狀態，放在量測檢查之前，量測失效時仍會照常啟動。
        pumpTicks = PumpAFailed ? Math.Min(pumpTicks + 1, BackupDelayTicks) : 0;
        if (stopA && PumpBFailed && !PumpAFailed) stopA = false;

        if (!FreezeA) SensorA = level;
        double[] valid = new[] { SensorA, sensorB ?? level, sensorC ?? level }.Where(double.IsFinite).Order().ToArray();
        // 偏差警報獨立計時。即使這次掃描因量測失效跳機，仍須持續報告傳送器故障。
        bool mismatch = valid.Length < 3 || valid[1] - valid[0] > 50 || valid[2] - valid[1] > 50;
        const int alarmTicks = 5 * SimulationClock.StepsPerSecond;
        deviationTicks = mismatch ? Math.Min(deviationTicks + 1, alarmTicks) : 0;
        Deviation = deviationTicks >= alarmTicks;
        // 水位要有兩支以上可用；其他保護量測只有一支，壞了就無法判斷，一律跳機。
        if (valid.Length < 2 || !double.IsFinite(SteamMPa)
            || !double.IsFinite(furnacePa) || !double.IsFinite(rpm) || !double.IsFinite(GasKPa)
            || !double.IsFinite(CondenserKPa) || !double.IsFinite(OilMPa) || !double.IsFinite(VibrationUm))
        {
            Latch(Trip.InvalidSensor); // 量測值保留上一次的有效值，控制迴路不會拿到無效數字
            return;
        }
        ValidSteamMPa = SteamMPa;

        // 控制用水位：三支取中值，只剩兩支取平均。
        Median = valid.Length == 3 ? valid[1] : valid[0] / 2 + valid[1] / 2;

        // 三支都正常時要兩支越界才跳機（三取二）；只剩兩支時一支越界就跳機，偏向安全。
        int needed = valid.Length == 3 ? 2 : 1;
        Check(Trip.LowLevel, valid.Count(v => v <= -250) >= needed, 3);
        Check(Trip.HighLevel, valid.Count(v => v >= 250) >= needed, 3);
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
        Check(Trip.Breaker, BreakerOpen);
    }
}
