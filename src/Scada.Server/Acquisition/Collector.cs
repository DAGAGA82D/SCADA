using System.Net;
using System.Runtime.CompilerServices;
using FluentModbus;
using Shared;

[assembly: InternalsVisibleTo("Scada.Server.Tests")]

namespace Scada.Server.Acquisition;

public sealed class Collector
{
    readonly IPEndPoint endpoint;
    readonly int timeoutMs;

    public Collector() : this(15020) { }

    // 整合測試用臨時連接埠，並可放寬逾時；平常固定為 300 毫秒。位址固定為本機。
    internal Collector(int port, int timeoutMs = 300)
    {
        endpoint = new IPEndPoint(IPAddress.Loopback, port);
        this.timeoutMs = timeoutMs;
    }

    // 一站一條連線，單站超時不會污染其他站的資料。
    public Reading[] Counters { get; } = new Reading[3];
    public Reading[] Read()
    {
        var results = new Reading[3][];
        Parallel.For(0, results.Length, i => results[i] = ReadStation(i + 1));
        return results.SelectMany(station => station).ToArray();
    }

    Reading[] ReadStation(int station)
    {
        var blocks = Blocks.Where(block => block.Station == station).ToArray();
        var readings = new List<Reading>();
        using var client = new ModbusTcpClient { ConnectTimeout = timeoutMs, ReadTimeout = timeoutMs };
        try
        {
            client.Connect(endpoint, ModbusEndianness.BigEndian);
            foreach (var block in blocks)
            {
                var points = block.Points;
                if (block.Discrete)
                {
                    // FC02 從最低位元起算，各站狀態量皆少於八點。
                    byte bits = client.ReadDiscreteInputs(station, block.Start, points.Length)[0];
                    for (int i = 0; i < points.Length; i++)
                        readings.Add(points[i].Decode(station, (ushort)((bits >> i) & 1)));
                }
                else
                {
                    var words = client.ReadInputRegisters<ushort>(station, block.Start, points.Length);
                    for (int i = 0; i < points.Length; i++)
                        readings.Add(points[i].Decode(station, words[i]));
                }
            }
            var count = client.ReadInputRegisters<ushort>(station, 102, 1)[0];
            Counters[station-1] = new($"REJECT_{station}", station, count, "", Quality.Good, 0, 65535);
            return readings.ToArray();
        }
        catch (Exception error)
        {
            // 用戶端可能在連線、讀取或解碼時失敗。捨棄同站已讀的部分，下一輪重新連線。
            System.Diagnostics.Trace.TraceWarning($"站 {station} 採集失敗：{error.Message}");
            Counters[station-1] = new($"REJECT_{station}", station, null, "", Quality.Bad, 0, 65535);
            return blocks.SelectMany(block => block.Points)
                .Select(point => point.Decode(station, null)).ToArray();
        }
    }

    sealed record Point(string Tag, string Unit = "", double Min = 0, double Max = 1, double Scale = 1)
    {
        public Reading Decode(int station, ushort? raw)
        {
            if (raw is null) return new(Tag, station, null, Unit, Quality.Bad, Min, Max);
            // 點位表中只有下限為負的點使用 int16，例如爐膛壓力。汽機轉速須保留 uint16。
            int number = Min < 0 ? unchecked((short)raw.Value) : raw.Value;
            double value = number / Scale;
            var quality = value < Min || value > Max ? Quality.OutOfRange : Quality.Good;
            return new(Tag, station, value, Unit, quality, Min, Max);
        }
    }

    // 依 docs/reference/tags.md，每組內的順序為連續位址。
    sealed record Block(int Station, int Start, Point[] Points, bool Discrete = false);

    static readonly Block[] Blocks =
    [
        new(1, 0, [
            new("LT-101", "mm", -400, 400, 10),
            new("PT-101", "MPa", 0, 16, 100),
            new("PT-102", "MPa", 0, 16, 100),
            new("TT-102", "°C", 0, 600, 10),
            new("FT-102", "t/h", 0, 450, 10),
            new("FT-101", "t/h", 0, 450, 10),
            new("PT-103", "Pa", -4000, 4000),
            new("AT-101", "%", 0, 25, 100),
            new("FT-103", "Nm³/h", 0, 35000),
            new("PT-104", "kPa", 0, 500, 10),
            new("LT-101A", "mm", -400, 400, 10),
            new("LT-101B", "mm", -400, 400, 10),
            new("LT-101C", "mm", -400, 400, 10)
        ]),
        new(1, 0, [new("XS-101"), new("BS-101"), new("FDF-101"), new("IDF-101"),
            new("BFP-101A"), new("BFP-101B")], Discrete: true),
        new(1, 20, [
            new("LIC-101.SP", "mm", -50, 50, 10),
            new("PIC-102.SP", "MPa", 8, 10.2, 100),
            new("TIC-102.SP", "°C", 520, 542, 10),
            new("AIC-101.SP", "%", 1.5, 5, 100)
        ]),
        new(1, 110, [new("FIRST_OUT", "", 0, 18), new("DEVIATION"), new("VACUUM_ALARM"), new("SPEED", "×", 1, 10)]),
        new(2, 0, [
            new("ST-201", "rpm", 0, 4500, 10),
            new("PT-201", "kPa", 0, 110, 100),
            new("PT-202", "MPa", 0, 0.4, 1000),
            new("VT-201", "µm", 0, 400),
            new("TT-201", "°C", 0, 150, 10),
            new("ZT-201", "%", 0, 100, 10)
        ]),
        new(2, 0, [new("XS-201"), new("LOP-201A"), new("LOP-201B")], Discrete: true),
        new(3, 0, [
            new("JT-301", "MW", -20, 130, 10),
            new("QT-301", "MVAr", -80, 80, 10),
            new("ET-301", "kV", 0, 18, 100),
            new("IT-301", "A", 0, 8000),
            new("ST-301", "Hz", 0, 70, 100),
            new("TT-301", "°C", 0, 180, 10)
        ]),
        new(3, 0, [new("XS-301"), new("XS-302")], Discrete: true),
        new(3, 20, [new("JIC-301.SP", "MW", 30, 100, 10)])
    ];
}
