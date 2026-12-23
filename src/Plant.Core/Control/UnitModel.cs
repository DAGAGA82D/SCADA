namespace Plant.Core;

public sealed class UnitModel
{
    // 設定值依點位表與控制迴路文件。M1 全部固定，M2 起除爐膛壓力外，改為可由命令區調整。
    public double LevelSetpointMm { get; private set; } = 0;
    public double PressureSetpointMPa { get; private set; } = 10;
    public double TemperatureSetpointC { get; private set; } = 540;
    public double OxygenSetpointPercent { get; private set; } = 2.5;
    public const double FurnaceSetpointPa = -50;

    public VirtualPlc Plc { get; } = new();
    public Boiler Boiler { get; } = new();
    public Turbine Turbine { get; } = new();
    public SimulationClock Clock { get; } = new();
    public double TargetMW { get; private set; } = 100;
    public double RampMW { get; private set; } = 100;
    public double FeedKgS { get; private set; } = 100;
    public double Fuel { get; private set; } = 1;
    public double Air { get; private set; } = 1;

    // 執行機構偏差：閥門或擋板的實際動作與控制輸出不同，用來測試 PI 能否修正持續干擾。
    // 噴水與引風為加上的偏差量，送風為實際值與指令的比例（皆以滿載值為 1）。
    // 指定時就檢查範圍，否則無效值會讓 Step 算到一半才報錯，留下只更新一部分的模型。
    // field 是編譯器替屬性準備的儲存欄位；CheckRange 丟出例外時不會執行指定，因此保留舊值。
    // 噴水：閥門全行程是 0 到 1，偏差最多一個全行程。
    public double SprayBias { get; set => field = CheckRange(value, -1, 1, nameof(SprayBias)); }
    // 引風：控制輸出是 0 到 1.5，偏差最多一個全行程。
    public double DraftBias { get; set => field = CheckRange(value, -1.5, 1.5, nameof(DraftBias)); }
    // 送風：0 代表完全沒有風，1 代表與指令相同，最多為指令的 2 倍。風量不可能是負的。
    public double AirScale { get; set => field = CheckRange(value, 0, 2, nameof(AirScale)); } = 1;

    // 模擬用 PI 增益、輸出下限、上限
    readonly PiController level = new(0.6, 0.012, 0, 125);
    readonly PiController feed = new(0.4, 0.15, 0, 125);
    readonly PiController pressure = new(0.25, 0.002, 0, 1.25);
    // 含氧量 ≈ 21 − 18.5 × 燃料 ÷ 送風。設定範圍 1.5 到 5.0 % 需要送風修正 −5.1 % 到 +15.6 %，上下限再留一點餘裕。
    readonly PiController oxygen = new(0.02, 0.003, -0.06, 0.17);
    readonly PiController temperature = new(0.02, 0.001, 0, 1);
    // 引風上限需大於最高送風量：汽壓需求上限 1.25 × 含氧修正上限 1.17 ≈ 1.46。
    readonly PiController furnace = new(0.0004, 0.0001, 0, 1.5);
    readonly PiController load = new(0.3, 0.2, 0, 100);

    // 允許範圍依點位表，單位為工程值。超出範圍或無效數字（NaN 的比較結果一律為 false）都拒絕，設定值不變。
    static bool InRange(double value, double min, double max) => value >= min && value <= max;

    // 執行機構偏差只由程式設定，超出範圍代表程式寫錯，所以丟出例外，而不是像操作指令那樣回傳 false。
    static double CheckRange(double value, double min, double max, string name) =>
        InRange(value, min, max) ? value
            : throw new ArgumentOutOfRangeException(name, value, $"必須在 {min} 到 {max} 之間。");

    public bool SetLevel(double mm)
    {
        if (!InRange(mm, -50, 50)) return false;
        LevelSetpointMm = mm;
        return true;
    }

    public bool SetPressure(double mpa)
    {
        if (!InRange(mpa, 8.0, 10.2)) return false;
        PressureSetpointMPa = mpa;
        return true;
    }

    public bool SetTemperature(double celsius)
    {
        if (!InRange(celsius, 520, 542)) return false;
        TemperatureSetpointC = celsius;
        return true;
    }

    public bool SetOxygen(double percent)
    {
        if (!InRange(percent, 1.5, 5.0)) return false;
        OxygenSetpointPercent = percent;
        return true;
    }

    public bool SetLoad(double mw)
    {
        if (!InRange(mw, 30, 100)) return false;
        TargetMW = mw;
        return true;
    }

    public void Step(double heatingValue = 1, double levelNoiseMm = 0, double pressureNoiseMPa = 0)
    {
        // 熱值是模型輸入而不是量測值；無效代表程式有錯，立即報錯。
        // 量測雜訊則可以是無效值，用來模擬傳送器故障，由控制器判斷並跳機。
        if (!double.IsFinite(heatingValue) || heatingValue <= 0)
            throw new ArgumentOutOfRangeException(nameof(heatingValue));
        Plc.SteamMPa = Boiler.SteamMPa + pressureNoiseMPa;
        Plc.Scan(Boiler.LevelMm + levelNoiseMm, Boiler.FurnacePa, Turbine.SpeedRpm);
        const double limit = 3.0 / 60 * Dynamics.Dt;
        RampMW += Math.Clamp(TargetMW - RampMW, -limit, limit);
        double droopMW = (Turbine.SpeedRpm - 3600) / (3600 * 0.05) * 100;
        double valve = load.Update(RampMW - Turbine.PowerMW - droopMW, 0.82 * RampMW);
        // 斷路器打開就與電網解聯，不論控制器是否已發現。
        Turbine.Step(Boiler.SteamMPa, Plc.Tripped ? 0 : valve, !Plc.Tripped && !Plc.BreakerOpen);

        // 三元素給水：蒸汽流量預估需求，水位偏差修正，再追蹤實際給水。
        double required = level.Update(LevelSetpointMm - Plc.Median, Turbine.SteamKgS);
        double pump = feed.Update(required - FeedKgS, required);
        FeedKgS = !Plc.PumpA && !Plc.PumpB ? 0 : Dynamics.Lag(FeedKgS, pump, 1);

        double demand = pressure.Update(PressureSetpointMPa - Plc.ValidSteamMPa, RampMW / 100);
        double trim = oxygen.Update(OxygenSetpointPercent - Boiler.OxygenPercent);
        // 加燃料前需有足夠送風，減風前先等燃料減少。
        double airDemand = Math.Max(demand, Fuel) * (1 + trim);
        Fuel = Plc.Tripped ? 0 : Dynamics.Lag(Fuel, Math.Min(demand, Air / (1 + trim)), 1);
        Air = Dynamics.Lag(Air, airDemand, 1);
        double draft = furnace.Update(Boiler.FurnacePa - FurnaceSetpointPa, Air);
        double spray = temperature.Update(Boiler.TemperatureC - TemperatureSetpointC, 0.5);
        Boiler.Step(Turbine.SteamKgS, FeedKgS, Fuel, Air * AirScale, draft + DraftBias, spray + SprayBias, heatingValue);
        Clock.Advance();
    }
}
