using Plant.Core;

public sealed class Scenario
{
    public int Speed { get; private set; } = 1;
    public Simulation Sim { get; private set; } = new();
    long offlineUntil;
    public bool ElectricalOffline => Environment.TickCount64 < offlineUntil;
    bool feedHold;
    bool vacuumLoss;

    public void Tick()
    {
        var plc = Sim.Unit.Plc;
        // T06 每秒升高 1 kPa。每步對齊 PT-201 的 0.01 kPa 精度，避免 12 kPa 警報晚一次掃描。
        if (vacuumLoss) plc.CondenserKPa = Math.Min(26, Math.Round(plc.CondenserKPa + Dynamics.Dt, 2));
        Sim.Tick();
        // T05：真實水位比卡住的讀值低 80 mm 才恢復給水。依水位差而不是固定秒數，
        // 低負載時水位下降較慢，也一定會超過 50 mm 的偏差警報門檻。
        // 若中途跳機，蒸汽停止、水位不再下降，因此跳機時也要恢復。
        if (feedHold && (plc.Tripped || Sim.Unit.Boiler.LevelMm <= plc.SensorA - 80))
        {
            plc.PumpAFailed = plc.PumpBFailed = false;
            feedHold = false;
        }
    }

    public int Execute(int station, int code, short value)
    {
        var u = Sim.Unit;
        var p = u.Plc;
        if (station is < 1 or > 3) return 3;
        if (code == 90)
        {
            if (value != 0) return 1;
            p.Latch(station switch { 1 => Trip.ManualFuel, 2 => Trip.ManualTurbine, _ => Trip.ManualBreaker });
            return 0;
        }
        if (station == 1 && code == 99)
        {
            if (value != 0) return 1;
            Sim = new Simulation();
            offlineUntil = 0;
            feedHold = false;
            vacuumLoss = false;
            Speed = 1;
            return 0;
        }
        // 倍速是教官功能，不是機組指令，跳機後仍可切換。
        if (station == 1 && code == 98)
        {
            if (value is not (1 or 5 or 10)) return 1;
            Speed = value;
            return 0;
        }
        if (p.Tripped) return 2;
        if (station == 1 && code is 30 or 31) return p.SwitchPump(code == 30, value);
        // 指令碼即設定值回讀位址，參數依點位表倍率換回工程值。
        if (station == 1 && code is >= 20 and <= 23)
        {
            bool accepted = code switch
            {
                20 => u.SetLevel(value / 10.0),
                21 => u.SetPressure(value / 100.0),
                22 => u.SetTemperature(value / 10.0),
                _ => u.SetOxygen(value / 100.0)
            };
            return accepted ? 0 : 1;
        }
        if (station == 3 && code == 20) return u.SetLoad(value / 10.0) ? 0 : 1;
        if (station != 1 || code != 97) return 3;
        switch (value)
        {
            case 3: case 4: case 5:
                if (p.PumpAFailed || p.FreezeA) return 2;
                p.PumpAFailed = true;
                p.PumpBFailed = value != 3;
                // T05 卡住傳送器 A，並暫停給水，讓真實水位離開卡住的讀值。
                if (value == 5)
                {
                    p.FreezeA = true;
                    feedHold = true;
                }
                break;
            case 6: vacuumLoss = true; break;
            // 只打開斷路器，由控制器在下一次掃描偵測並跳機。
            case 7: p.BreakerOpen = true; break;
            case 9: offlineUntil = Environment.TickCount64 + 12000; break;
            default: return 1;
        }
        return 0;
    }
}
