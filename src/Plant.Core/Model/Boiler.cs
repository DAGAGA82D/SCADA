namespace Plant.Core;

// 流量使用 kg/s，燃氣、送風與引風以滿載值為 1。
public sealed class Boiler
{
    // 滿載燃料輸入：28,000 Nm³/h × 36 MJ/Nm³ ÷ 3600 = 280 MW（1 MW = 1 MJ/s）。
    // 簡化假設：不另計鍋爐熱損失，滿載蒸汽帶走的熱量也視為 280 MW。
    const double RatedHeatMW = 280;

    public double DrumMPa { get; private set; } = 11;
    public double SteamMPa { get; private set; } = 10;
    public double TemperatureC { get; private set; } = 540;
    public double FurnacePa { get; private set; } = -50;
    public double OxygenPercent { get; private set; } = 2.5;
    public double LevelMm => inventoryMm + swellMm;

    double inventoryMm, swellMm;
    double heat = 1;

    public void Step(double steam, double water, double fuel = 1, double air = 1,
        double draft = 1, double spray = 0.5, double heatingValue = 1)
    {
        heat = Dynamics.Lag(heat, fuel * heatingValue, 25);
        double imbalance = heat - steam / 100;
        DrumMPa = Math.Max(0, DrumMPa + RatedHeatMW * imbalance * Dynamics.Dt / 2000);
        SteamMPa = Math.Max(0, DrumMPa - Math.Pow(steam / 100, 2));

        inventoryMm += (water - steam) * Dynamics.Dt * 1000 / (16 * 672);
        // 汽壓下降使汽泡膨脹，短暫掩蓋實際存水量下降。
        swellMm = Dynamics.Lag(swellMm, -150 * imbalance, 4);
        TemperatureC = Dynamics.Lag(TemperatureC, 540 + 60 * imbalance - 40 * (spray - 0.5), 15);
        FurnacePa = Dynamics.Lag(FurnacePa, -50 + 2000 * (air - draft), 2);
        OxygenPercent = Dynamics.Lag(OxygenPercent,
            Math.Clamp(21 - 18.5 * fuel / Math.Max(air, 0.01), 0, 21), 3);
    }
}
