namespace Plant.Core;

// 固定種子讓同一情境可重播。量測雜訊也會回到下一步的控制迴路。
public sealed class Simulation(int seed = 101)
{
    readonly Random random = new(seed);
    public UnitModel Unit { get; } = new();
    public double HeatRatio { get; private set; } = 1;
    double levelNoiseMm, pressureNoiseMPa;
    public double LevelMm => Unit.Boiler.LevelMm + levelNoiseMm;
    public double PressureMPa => Unit.Boiler.SteamMPa + pressureNoiseMPa;
    double Noise() => 2 * random.NextDouble() - 1;

    public void Tick()
    {
        HeatRatio = Dynamics.Lag(HeatRatio, 1 + Noise() * 0.02, 5);
        Unit.Step(HeatRatio, levelNoiseMm, pressureNoiseMPa);
        levelNoiseMm = Noise();
        pressureNoiseMPa = Noise() * 0.005;
    }
}
