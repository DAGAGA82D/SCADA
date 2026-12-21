namespace Plant.Core;

public sealed class Turbine
{
    public double ValvePercent { get; private set; } = 82;
    public double SpeedRpm { get; private set; } = 3600;
    public double SteamKgS { get; private set; } = 100;
    public double PowerMW { get; private set; } = 100;

    public void Step(double steamMPa, double valveDemand, bool connected)
    {
        ValvePercent = Dynamics.Lag(ValvePercent, Math.Clamp(valveDemand, 0, 100), 0.3);
        SteamKgS = 100 * ValvePercent / 82 * Math.Sqrt(Math.Max(0, steamMPa) / 10);
        // 滿載每公斤蒸汽約做功 1 MJ。併網時電網鎖定轉速。
        PowerMW = connected ? SteamKgS : 0;
        double lossRpmPerSecond = SpeedRpm / 300 * Math.Clamp(1 - SteamKgS / 100, 0, 1);
        SpeedRpm = connected ? 3600 :
            SpeedRpm + Dynamics.Dt * (3600 * (SteamKgS / 100) / (2 * 5) - lossRpmPerSecond);
    }
}
