using Plant.Core;

public sealed class Scenario
{
    public int Speed { get; private set; } = 1;
    public Simulation Sim { get; private set; } = new();
    int interruption;
    bool vacuumLoss;

    public void Tick()
    {
        var plc = Sim.Unit.Plc;
        if (vacuumLoss) plc.CondenserKPa = Math.Min(26, plc.CondenserKPa + Dynamics.Dt);
        Sim.Tick();
        if (interruption > 0 && --interruption == 0)
            plc.PumpAFailed = plc.PumpBFailed = false;
    }

    public int Execute(int station, int code, short value)
    {
        var u = Sim.Unit;
        var p = u.Plc;
        if (code == 90 && value == 0)
        {
            p.Latch(station switch { 1 => Trip.ManualFuel, 2 => Trip.ManualTurbine, _ => Trip.Breaker });
            return 0;
        }
        if (station == 1 && code == 99 && value == 0)
        {
            Sim = new Simulation();
            interruption = 0;
            vacuumLoss = false;
            Speed = 1;
            return 0;
        }
        if (p.Tripped) return 2;
        if (station == 1 && code is >= 20 and <= 23) return u.SetBoiler(code, value) ? 0 : 1;
        if (station == 3 && code == 20) return u.SetLoad(value / 10.0) ? 0 : 1;
        if (station != 1) return 3;
        if (code == 98)
        {
            if (value is not (1 or 5 or 10)) return 1;
            Speed = value;
            return 0;
        }
        if (code != 97) return 3;
        switch (value)
        {
            case 3: case 4: case 5:
                if (p.PumpAFailed || p.FreezeA) return 2;
                p.PumpAFailed = true;
                p.PumpBFailed = value != 3;
                // T05 暫停給水十秒，讓真實水位離開卡住的讀值。
                if (value == 5)
                {
                    p.FreezeA = true;
                    interruption = 10 * SimulationClock.StepsPerSecond;
                }
                break;
            case 6: vacuumLoss = true; break;
            case 7: p.Latch(Trip.Breaker); break;
            default: return 1;
        }
        return 0;
    }
}
