using Plant.Core;
using System.Globalization;

CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
if (args.Contains("--live"))
{
    using var server = new LocalServer(15020);
    using var stop = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Cancel(); };
    Console.WriteLine("M2 | Modbus TCP 127.0.0.1:15020 | Ctrl+C 結束");
    try { await server.Run(stop.Token); }
    catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    return;
}

Directory.CreateDirectory("output");
Run("T01", 100, 1800);
Run("T02", 70, 660); // 降載 10 分鐘，再觀察 1 分鐘。

static void Run(string scenario, int targetMW, int seconds)
{
    var sim = new Simulation();
    var unit = sim.Unit;
    var boiler = unit.Boiler;
    var turbine = unit.Turbine;
    if (!unit.SetLoad(targetMW)) throw new ArgumentOutOfRangeException(nameof(targetMW));

    string path = Path.GetFullPath($"output/{scenario}.csv");
    using var csv = File.CreateText(path);
    csv.WriteLine("seconds,MW,level_mm,steam_MPa,steam_C,steam_tph,feed_tph,fuel_Nm3h,O2_pct,furnace_Pa," +
                  "target_MW,ramp_MW,drum_MPa,speed_rpm,valve_pct,heating_MJ_Nm3");
    double peakLevel = 0, peakPressureError = 0;
    for (int step = 0; step <= seconds * SimulationClock.StepsPerSecond; step++)
    {
        if (step > 0) sim.Tick();
        peakLevel = Math.Max(peakLevel, Math.Abs(sim.LevelMm));
        peakPressureError = Math.Max(peakPressureError, Math.Abs(sim.PressureMPa - 10));

        // 每秒記錄一筆，kg/s 乘 3.6 換算為 t/h。
        if (step % SimulationClock.StepsPerSecond != 0) continue;
        csv.WriteLine($"{unit.Clock.Seconds:F0},{turbine.PowerMW:F3},{sim.LevelMm:F3},{sim.PressureMPa:F4}," +
            $"{boiler.TemperatureC:F2},{turbine.SteamKgS*3.6:F2},{unit.FeedKgS*3.6:F2}," +
            $"{unit.Fuel*28000:F0},{boiler.OxygenPercent:F3},{boiler.FurnacePa:F1}," +
            $"{targetMW},{unit.RampMW:F2},{boiler.DrumMPa:F4},{turbine.SpeedRpm:F1}," +
            $"{turbine.ValvePercent:F2},{sim.HeatRatio*36:F5}");
    }
    Console.WriteLine($"{scenario} | {seconds} s | {turbine.PowerMW:F3} MW | " +
        $"最大水位偏差 {peakLevel:F3} mm | 最大主汽壓偏差 {peakPressureError:F4} MPa");
    Console.WriteLine(path);
}
