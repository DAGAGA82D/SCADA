using System.ComponentModel;
using System.Windows.Media;
using Shared;

namespace Scada.Hmi;

public record Row(string Tag, string Name, string Unit, string Value, string Problem, string Hint);
public record Panel(string Number, string Name, string Status, Row[] Rows);
public record Trace(string Name, string Scale, Geometry Line);
public record Contact(string Tag, string Name, bool? Active, string State);
public record ContactStation(string Name, Contact[] Inputs);

public class Overview : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    public Panel[] Panels { get; private set; } = [];
    public ContactStation[] Contacts { get; private set; } = [];
    public Trace[] Trends { get; private set; } = [];
    public string Output { get; private set; } = "";
    public string State { get; private set; } = "";
    public string Status { get; private set; } = "";
    public string Cause { get; private set; } = "";
    public string Notes { get; private set; } = "";
    public string Updated { get; private set; } = "";
    public string Period { get; private set; } = "";
    public bool Warning { get; private set; }

    static readonly string[] causes = ["尚無跳機", "汽鼓水位過低", "汽鼓水位過高", "爐膛高壓", "爐膛低壓",
        "失去火焰", "送風機停止", "引風機停止", "燃氣低壓", "汽機超速", "冷凝器高壓", "油壓過低",
        "振動過大", "發電機保護", "手動燃料跳脫", "手動汽機跳脫", "斷路器意外開啟", "量測失效", "手動斷路器跳脫"];
    readonly Dictionary<string, Reading> current = new();
    Dictionary<string, decimal> limits = new();
    readonly Dictionary<string, double> lastGood = new();
    readonly Queue<(DateTimeOffset time, double?[] values)> history = new();
    DateTimeOffset? timestamp;
    bool stale = true;

    public Overview() => Refresh();

    // 每 200 毫秒檢查一次，預留一次檢查時間，確保 3 秒內標示失效。
    internal static bool IsFresh(DateTimeOffset timestamp)
    {
        var age = DateTimeOffset.UtcNow - timestamp;
        return age >= TimeSpan.Zero && age < TimeSpan.FromSeconds(2.8);
    }

    public void Receive(Snapshot data)
    {
        if (!IsFresh(data.Timestamp)) { CheckAge(); return; }
        current.Clear();
        limits = data.Limits;
        timestamp = data.Timestamp;
        stale = false;
        foreach (var r in data.Readings)
        {
            current[r.Tag] = r;
            if (r.Quality == Quality.Good && r.Value is double v) lastGood[r.Tag] = v;
        }
        history.Enqueue((data.Timestamp, [Good("JT-301"), Good("PT-102"), Good("LT-101")]));
        while (history.Count > 1801 || data.Timestamp - history.Peek().time > TimeSpan.FromMinutes(30))
            history.Dequeue();
        Refresh();
    }

    public void CheckAge()
    {
        if (stale || (timestamp.HasValue && IsFresh(timestamp.Value))) return;
        stale = true;
        Refresh();
    }

    double? Good(string tag) => !stale && current.TryGetValue(tag, out var r) && r.Quality == Quality.Good ? r.Value : null;

    Row Measure(string tag, string name, string hint = "", string format = "F1")
    {
        var r = current.GetValueOrDefault(tag);
        string problem = Good(tag) != null ? "" : !stale && r?.Quality == Quality.OutOfRange ? "超量程" : "失效";
        double? value = stale || r?.Quality == Quality.Bad ? lastGood.GetValueOrDefault(tag) : r?.Value;
        if (problem == "失效" && !lastGood.ContainsKey(tag)) value = null;
        var text = value?.ToString(format) ?? "—";
        if (value.HasValue && tag == "XS-301") text = value == 1 ? "合閘" : "開啟";
        if (value.HasValue && tag.StartsWith("LOP")) text = value == 1 ? "運轉" : "停止";
        bool hasLow = limits.TryGetValue(tag + ".L", out var low);
        bool hasHigh = limits.TryGetValue(tag + ".H", out var high);
        if (hasLow && hasHigh) hint = low == -high ? $"±{high}" : $"{low}–{high}";
        else if (hasLow) hint = $"> {low}";
        else if (hasHigh) hint = $"< {high}";
        return new Row(tag,name,r?.Unit ?? "",text,problem,hint);
    }

    string Station(int id)
    {
        var data = current.Values.Where(r => r.Station == id).ToArray();
        if (stale || data.Length == 0 || data.Any(r => r.Quality == Quality.Bad ||
            (r.Quality == Quality.Good && r.Value == null))) return "失效";
        return data.Any(r => r.Quality == Quality.OutOfRange) ? "超量程" : "在線";
    }

    // DI 不使用最後有效值，以免斷線後仍顯示接點動作或復歸。
    Contact Input(string tag, string name)
    {
        return Good(tag) switch
        {
            1 => new(tag, name, true, "1　動作"),
            0 => new(tag, name, false, "0　未動作"),
            _ => new(tag, name, null, stale ? "已離線" : "資料失效")
        };
    }

    void Refresh()
    {
        // 各站接點按 FC02 位址排序，從 0 開始。
        ContactStation[] contacts = [
            new("01　鍋爐站", [
                Input("XS-101", "主燃料跳脫（MFT）"), Input("BS-101", "爐膛有火焰"),
                Input("FDF-101", "送風機運轉"), Input("IDF-101", "引風機運轉"),
                Input("BFP-101A", "給水泵 A 運轉"), Input("BFP-101B", "給水泵 B 運轉")]),
            new("02　汽機站", [
                Input("XS-201", "汽機跳脫"), Input("LOP-201A", "主潤滑油泵運轉"),
                Input("LOP-201B", "備用油泵運轉")]),
            new("03　電氣站", [
                Input("XS-301", "發電機斷路器合閘"), Input("XS-302", "發電機保護動作")])
        ];
        // 資料未變時保留按鈕和鍵盤焦點。
        if (!Contacts.SelectMany(s => s.Inputs).SequenceEqual(contacts.SelectMany(s => s.Inputs)))
            Contacts = contacts;
        Panels = [
            new("01", "鍋爐", Station(1), [
                Measure("LT-101","汽鼓水位","±100"),
                Measure("PT-102","主蒸汽壓力","< 10.5","F2"),
                Measure("TT-102","主蒸汽溫度","510–548"),
                Measure("FT-101","給水流量"), Measure("FT-102","蒸汽流量"),
                Measure("PT-103","爐膛壓力","±1000","F0"),
                Measure("AT-101","煙氣含氧量","> 1.2","F2"),
                Measure("PT-104","燃氣壓力","> 150")]),
            new("02", "汽機", Station(2), [
                Measure("ST-201","汽機轉速","< 3960"),
                Measure("ZT-201","調速汽門開度"),
                Measure("PT-201","冷凝器壓力","< 12","F2"),
                Measure("PT-202","潤滑油壓力","> 0.08","F3"),
                Measure("VT-201","軸承振動","< 125","F0"),
                Measure("TT-201","軸承溫度","< 100"),
                Measure("LOP-201A","主潤滑油泵"),Measure("LOP-201B","備用油泵")]),
            new("03", "電氣", Station(3), [
                Measure("JT-301","有效功率"), Measure("QT-301","無效功率"),
                Measure("ET-301","機端電壓","","F2"), Measure("IT-301","定子電流","","F0"),
                Measure("ST-301","頻率","","F2"), Measure("TT-301","定子繞組溫度","< 120"),
                Measure("JIC-301.SP","負載設定"),Measure("XS-301","發電機斷路器")])
        ];
        int online = Panels.Count(p => p.Status == "在線");
        var first = Good("FIRST_OUT");
        Cause = first is >= 0 && first < causes.Length ? causes[(int)first] : "資料失效";
        // 首出代碼失效時無法排除跳機，不可顯示成「已解聯」，一律落到「資料異常」。
        State = (first,Good("XS-301")) switch
        {
            (> 0, _) => "已跳機", (0,0) => "已解聯", (0,1) when online == 3 => "併網運轉",
            _ => "資料異常"
        };
        var power = Good("JT-301")?.ToString("F1") ?? "—";
        var frequency = Good("ST-301")?.ToString("F2") ?? "—";
        Output = $"{power} MW    /    {frequency} Hz";
        var messages = new List<string>();
        if (Good("DEVIATION") == 1) messages.Add("水位傳送器偏差");
        // 這是 PLC 固定 12 kPa 的訊號，與工程師可調的 SCADA 警報定值不同，所以註明來源。
        if (Good("VACUUM_ALARM") == 1) messages.Add("冷凝器高壓（PLC 12 kPa）");
        if (Good("BFP-101A") == 0 && Good("BFP-101B") == 0) messages.Add("給水泵全停");
        else if (Good("BFP-101A") == 1 && Good("BFP-101B") == 1) messages.Add("給水泵 A＋B 運轉");
        else if (Good("BFP-101B") == 1) messages.Add("給水泵 B 運轉");
        Notes = messages.Count > 0 ? string.Join("　",messages) : Good("BFP-101A") == 1 ? "給水泵 A 運轉" : "給水狀態未知";
        Warning = online < 3 || first != 0 || State != "併網運轉" || messages.Count > 0;
        Status = stale ? "即時資料失效　正在等待伺服器" : $"資料有效站數   {online} / 3　　模擬速度   {Good("SPEED")?.ToString() ?? "—"} ×";
        Updated = timestamp?.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd   HH:mm:ss") ?? "—";
        Trends = [Plot(0,"有效功率","−20 – 130 MW",-20,130), Plot(1,"主蒸汽壓力","0 – 16 MPa",0,16),
            Plot(2,"汽鼓水位","±400 mm",-400,400)];
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    }

    Trace Plot(int index,string name,string scale,double min,double max)
    {
        var line = new StreamGeometry();
        if (history.Count == 0 || !timestamp.HasValue) return new(name,scale,line);
        var start = history.Peek().time;
        Period = $"{start.ToOffset(TimeSpan.FromHours(8)):HH:mm:ss}  —  {timestamp.Value.ToOffset(TimeSpan.FromHours(8)):HH:mm:ss}";
        double duration = Math.Max(1,(timestamp.Value - start).TotalSeconds);
        using var pen = line.Open();
        DateTimeOffset? previous = null;
        foreach (var sample in history)
        {
            if (sample.values[index] is not double v) { previous = null; continue; }
            double x = 500 * (sample.time-start).TotalSeconds / duration;
            double y = 36 - 34 * (v-min)/(max-min);
            if (previous == null || (sample.time-previous.Value).TotalSeconds >= 3)
                pen.BeginFigure(new(x,y),false,false);
            pen.LineTo(new(x,y),true,false);
            previous = sample.time;
        }
        return new(name,scale,line);
    }
}
