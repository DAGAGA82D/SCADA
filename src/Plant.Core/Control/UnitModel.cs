namespace Plant.Core;

public sealed class UnitModel
{
    // 設定值依點位表與控制迴路文件。M1 全部固定，M2 起除爐膛壓力外，改為可由命令區調整。
    public const double LevelSetpointMm = 0;
    public const double PressureSetpointMPa = 10;
    public const double TemperatureSetpointC = 540;
    public const double OxygenSetpointPercent = 2.5;
    public const double FurnaceSetpointPa = -50;

    public Boiler Boiler { get; } = new();
    public Turbine Turbine { get; } = new();
    public SimulationClock Clock { get; } = new();
    public double TargetMW { get; private set; } = 100;
    public double RampMW { get; private set; } = 100;
    public double FeedKgS { get; private set; } = 100;
    public double Fuel { get; private set; } = 1;
    public double Air { get; private set; } = 1;

    // 模擬用 PI 增益、輸出下限、上限
    readonly PiController level = new(0.6, 0.012, 0, 125);
    readonly PiController feed = new(0.4, 0.15, 0, 125);
    readonly PiController pressure = new(0.25, 0.002, 0, 1.25);
    readonly PiController oxygen = new(0.02, 0.003, -0.05, 0.05);
    readonly PiController temperature = new(0.02, 0.001, 0, 1);
    readonly PiController furnace = new(0.0004, 0.0001, 0, 1.4);
    readonly PiController load = new(0.3, 0.2, 0, 100);

    public bool SetLoad(double mw)
    {
        if (!(mw >= 30 && mw <= 100)) return false;
        TargetMW = mw;
        return true;
    }

    public void Step(double heatingValue = 1, double levelNoiseMm = 0, double pressureNoiseMPa = 0)
    {
        const double limit = 3.0 / 60 * Dynamics.Dt;
        RampMW += Math.Clamp(TargetMW - RampMW, -limit, limit);
        double droopMW = (Turbine.SpeedRpm - 3600) / (3600 * 0.05) * 100;
        double valve = load.Update(RampMW - Turbine.PowerMW - droopMW, 0.82 * RampMW);
        Turbine.Step(Boiler.SteamMPa, valve, true);

        // 三元素給水：蒸汽流量預估需求，水位偏差修正，再追蹤實際給水。
        double required = level.Update(LevelSetpointMm - (Boiler.LevelMm + levelNoiseMm), Turbine.SteamKgS);
        double pump = feed.Update(required - FeedKgS, required);
        FeedKgS = Dynamics.Lag(FeedKgS, pump, 1);

        double demand = pressure.Update(PressureSetpointMPa - (Boiler.SteamMPa + pressureNoiseMPa), RampMW / 100);
        double trim = oxygen.Update(OxygenSetpointPercent - Boiler.OxygenPercent);
        // 加燃料前需有足夠送風，減風前先等燃料減少。
        double airDemand = Math.Max(demand, Fuel) * (1 + trim);
        Fuel = Dynamics.Lag(Fuel, Math.Min(demand, Air / (1 + trim)), 1);
        Air = Dynamics.Lag(Air, airDemand, 1);
        double draft = furnace.Update(Boiler.FurnacePa - FurnaceSetpointPa, Air);
        double spray = temperature.Update(Boiler.TemperatureC - TemperatureSetpointC, 0.5);
        Boiler.Step(Turbine.SteamKgS, FeedKgS, Fuel, Air, draft, spray, heatingValue);
        Clock.Advance();
    }
}
