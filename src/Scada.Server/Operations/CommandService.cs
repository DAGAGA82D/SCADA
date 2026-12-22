using System.Net;
using FluentModbus;
using Scada.Server.Access;
using Scada.Server.Alarms;
using Shared;

namespace Scada.Server.Operations;

public sealed class CommandService
{
    // 僅開放點位表中的指令。用戶端不能指定站號、位址或任意指令碼。
    sealed record Target(int Station, ushort Code, double Min, double Max, int Scale, int? Bit = null);
    static readonly Dictionary<string, Target> Targets = new()
    {
        ["LIC-101.SP"] = new(1, 20, -50, 50, 10),
        ["PIC-102.SP"] = new(1, 21, 8, 10.2, 100),
        ["TIC-102.SP"] = new(1, 22, 520, 542, 10),
        ["AIC-101.SP"] = new(1, 23, 1.5, 5, 100),
        ["JIC-301.SP"] = new(3, 20, 30, 100, 10),
        ["BFP-101A"] = new(1, 30, 0, 1, 1, 4),
        ["BFP-101B"] = new(1, 31, 0, 1, 1, 5)
    };

    readonly object gate = new();
    readonly IPEndPoint endpoint;
    ushort sequence = (ushort)Random.Shared.Next(1, 65536);
    public CommandService() : this(15020) { }
    internal CommandService(int port) => endpoint = new(IPAddress.Loopback, port);

    internal (int, CommandResult) Execute(HttpContext context, CommandRequest request,
        Sessions sessions, LiveState state, AlarmEngine alarms)
    {
        var readings = state.Fresh(DateTimeOffset.UtcNow)?.Readings ?? [];
        var old = readings.FirstOrDefault(r => r.Tag == request.Tag);
        string action = $"{request.Tag}  {old?.Value?.ToString() ?? "未知"} → {request.Value}";
        (int, CommandResult) Finish(int status, string message)
        {
            sessions.Log(context, action, $"{status} {message}", request.Tag, old?.Value, request.Value);
            return (status, new CommandResult(message, status == 200));
        }
        var role = sessions.Role(context);
        if (role is not ("Operator" or "Supervisor"))
            return Finish(role == null ? 401 : 403, "操作權限不足");
        if (request.Tag == null || !Targets.TryGetValue(request.Tag, out var target))
            return Finish(400, "不支援此點位");
        double value = request.Value;
        if (!double.IsFinite(value) || value < target.Min || value > target.Max)
            return Finish(400, $"超出範圍 {target.Min} 至 {target.Max}");
        var raw = (short)Math.Round(value * target.Scale);
        if (raw / (double)target.Scale != value) return Finish(400, "超出點位精度");
        if (old is not { Quality: Quality.Good, Value: not null })
            return Finish(503, "點位資料失效");
        if (target.Bit != null && value == 0)
        {
            string other = target.Bit == 4 ? "BFP-101B" : "BFP-101A";
            if (!readings.Any(r => r.Tag == other && r.Quality == Quality.Good && r.Value == 1))
                return Finish(409, "請先啟動另一台給水泵");
        }

        // 每次只處理一筆，避免兩個操作員互相覆蓋命令序號。
        if (!Monitor.TryEnter(gate)) return Finish(409, "已有指令執行中");
        try
        {
            sessions.Log(context, action, "準備送出", request.Tag, old.Value, value);
            var result = Exchange(target, raw, alarms);
            return Finish(result.status, result.message);
        }
        finally { Monitor.Exit(gate); }
    }

    (int status, string message) Exchange(Target target, short raw, AlarmEngine alarms)
    {
        const string unknown = "結果未知，請查看回讀值。未自動重送。";
        // 連線、寫入及兩次讀取各限 300 毫秒。
        using var client = new ModbusTcpClient { ConnectTimeout = 300, WriteTimeout = 300, ReadTimeout = 300 };
        try
        {
            client.Connect(endpoint, ModbusEndianness.BigEndian);
            ushort id = ++sequence;
            client.WriteMultipleRegisters<ushort>(target.Station, 100, [id, target.Code, unchecked((ushort)raw)]);
            var reply = client.ReadInputRegisters<ushort>(target.Station, 100, 3);
            if (reply[0] != id) return (409, unknown);
            if (reply[1] != 0)
            {
                alarms.MarkLocalRejection(target.Station, reply[2]);
                return (409, $"控制器拒絕，結果碼 {reply[1]}");
            }

            int readback = target.Bit is int bit
                ? client.ReadDiscreteInputs(target.Station, bit, 1)[0] & 1
                : client.ReadInputRegisters<short>(target.Station, target.Code, 1)[0];
            return readback == raw ? (200, "控制器已接受，回讀一致") : (409, "回讀不符，請確認現場狀態");
        }
        catch (Exception error)
        {
            System.Diagnostics.Trace.TraceWarning($"命令通訊失敗 {error.Message}");
            return (504, unknown);
        }
    }
}
