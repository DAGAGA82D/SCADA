using Plant.Core;
using static System.Buffers.Binary.BinaryPrimitives;

public sealed class Registers
{
    readonly Scenario scenario = new();
    readonly ushort[,] replies = new ushort[4,3];

    public void Advance()
    {
        lock (scenario)
            for (int i = 0; i < scenario.Speed; i++) scenario.Tick();
    }

    double[] Values(int station, int address)
    {
        var sim = scenario.Sim;
        var u = sim.Unit;
        var p = u.Plc;
        var t = u.Turbine;
        var b = u.Boiler;
        if (address == 100) return [replies[station,0], replies[station,1], replies[station,2]];
        if (address == 110) return [(int)p.FirstOut, p.Deviation ? 1 : 0, p.VacuumAlarm ? 1 : 0, scenario.Speed];
        if (address == 20 && station == 1)
            return [u.LevelSetpointMm*10, u.PressureSetpointMPa*100, u.TemperatureSetpointC*10, u.OxygenSetpointPercent*100];
        if (address == 20 && station == 3) return [u.TargetMW*10];
        return station switch
        {
            1 => [p.Median*10, b.DrumMPa*100, sim.PressureMPa*100, b.TemperatureC*10,
                t.SteamKgS*36, u.FeedKgS*36, b.FurnacePa, b.OxygenPercent*100, u.Fuel*28000,
                p.GasKPa*10, p.SensorA*10, p.Median*10, p.Median*10],
            2 => [t.SpeedRpm*10, p.CondenserKPa*100, p.OilMPa*1000, p.VibrationUm, 750, t.ValvePercent*10],
            _ => [t.PowerMW*10, p.Tripped ? 0 : 200, 1380, 4270*t.PowerMW/100, t.SpeedRpm/60*100, 950]
        };
    }

    bool[] Bits(int station)
    {
        var p = scenario.Sim.Unit.Plc;
        return station switch
        {
            1 => [p.Tripped, p.Flame && !p.Tripped, p.ForcedFan, p.InducedFan, p.PumpA, p.PumpB],
            2 => [p.Tripped, true, p.BackupOil],
            _ => [!p.Tripped && !p.BreakerOpen, p.GeneratorFault]
        };
    }

    // 每個請求與整次模擬步進互斥，網路等待不佔用此鎖。
    public byte[] Handle(int station, byte[] request)
    {
        byte fc = request[0];
        byte[] Error(byte reason) => [(byte)(fc | 128), reason];
        if (station is < 1 or > 3) return Error(11);
        if (fc is not (2 or 4 or 16)) return Error(1);
        if (request.Length != (fc == 16 ? 12 : 5)) return Error(3);
        ushort Word(int offset) => ReadUInt16BigEndian(request.AsSpan(offset));
        int start = Word(1), count = Word(3);
        if (count == 0) return Error(3);
        lock (scenario)
        {
            if (station == 3 && scenario.ElectricalOffline) return Error(11);
            if (fc == 16)
            {
                if (start != 100 || count != 3 || request[5] != 6) return Error(2);
                int result = scenario.Execute(station, Word(8), unchecked((short)Word(10)));
                replies[station,0] = Word(6);
                replies[station,1] = (ushort)result;
                if (result != 0) replies[station,2]++;
                return request[..5];
            }
            if (fc == 2)
            {
                var bits = Bits(station);
                if (start + count > bits.Length) return Error(2);
                byte packed = 0;
                for (int i = 0; i < count; i++)
                    if (bits[start+i]) packed |= (byte)(1 << i);
                return [2, 1, packed];
            }
            int block = start switch { >= 110 => 110, >= 100 => 100, >= 20 => 20, _ => 0 };
            if (block == 20 && station == 2) return Error(2);
            var values = Values(station, block);
            int index = start - block;
            if (index + count > values.Length) return Error(2);
            byte[] response = new byte[2 + count*2];
            response[0] = 4;
            response[1] = (byte)(count*2);
            for (int i = 0; i < count; i++)
                WriteUInt16BigEndian(response.AsSpan(2+i*2), unchecked((ushort)(int)Math.Round(values[index+i])));
            return response;
        }
    }
}
