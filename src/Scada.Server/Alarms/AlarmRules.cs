using Shared;

namespace Scada.Server.Alarms;

public sealed partial class AlarmEngine
{
    sealed record Limit(string Tag, bool High, decimal Threshold, string Message, string Priority, string Action);

    // 對照 docs/reference/alarm-table.md，水位與溫度各自獨立判斷高、低限。
    static readonly Limit[] Limits =
    [
        new("LT-101", false, -100, "汽鼓水位低", "高", "檢查給水泵與給水流量，必要時降載"),
        new("LT-101", true, 100, "汽鼓水位高", "高", "檢查給水控制是否過量"),
        new("PT-102", true, 10.5m, "主蒸汽壓力高", "高", "檢查燃料控制，降低燃燒率"),
        new("TT-102", true, 548, "主蒸汽溫度高", "高", "檢查減溫噴水"),
        new("TT-102", false, 510, "主蒸汽溫度低", "中", "減少噴水，暫停降載"),
        new("PT-103", true, 1000, "爐膛壓力高", "高", "檢查引風機與送風機"),
        new("PT-103", false, -1000, "爐膛壓力低", "高", "檢查引風機與送風機"),
        new("AT-101", false, 1.2m, "煙氣含氧量低", "高", "增加送風量"),
        new("PT-104", false, 150, "燃氣壓力低", "高", "檢查供氣，準備降載"),
        new("PT-201", true, 12, "冷凝器壓力高", "高", "檢查循環水與抽氣設備，降載"),
        new("PT-202", false, 0.08m, "潤滑油壓力低", "緊急", "確認備用油泵已啟動"),
        new("VT-201", true, 125, "軸承振動高", "高", "停止升載，觀察趨勢"),
        new("TT-201", true, 100, "軸承金屬溫度高", "高", "檢查潤滑油溫度與流量"),
        new("TT-301", true, 120, "定子繞組溫度高", "中", "檢查冷卻，降低無效功率")
    ];

    readonly Dictionary<int,DateTimeOffset> lastReply = new();
    readonly Dictionary<int,ushort> counters = new();
    readonly HashSet<(int station, ushort counter)> local = new();
    readonly Dictionary<int,int> failures = new();
    readonly Dictionary<int,ushort> pending = new();
    bool gasSuppressed;

    public void MarkLocalRejection(int station, ushort counter)
    {
        lock (gate) local.Add((station, counter));
    }

    public void Update(Snapshot sample)
    {
        lock (gate)
        {
            var now = sample.Timestamp;
            TrySaveBacklog();
            Expire(clock.GetUtcNow());
            var map = sample.Readings.ToDictionary(r => r.Tag);
            double? Good(string tag) => map.TryGetValue(tag, out var r) && r.Quality == Quality.Good ? r.Value : null;
            foreach (var station in sample.Readings.GroupBy(r => r.Station))
            {
                Communication(now, station.Key, station.Any(r => r.Quality != Quality.Bad));
                if (Good($"REJECT_{station.Key}") is double counter)
                    Rejections(now, station.Key, (ushort)counter);
            }

            var fuel = Good("XS-101");
            var turbine = Good("XS-201");
            var breaker = Good("XS-301");
            const string action = "依跳機程序確認機組安全停止";
            if (fuel.HasValue) Evaluate(now, "XS-101", "XS-101", fuel == 1, "主燃料跳脫", "緊急", action);
            if (turbine.HasValue) Evaluate(now, "XS-201", "XS-201", turbine == 1, "汽機跳脫", "緊急", action);
            if (breaker.HasValue) Evaluate(now, "XS-301", "XS-301", breaker == 0, "發電機斷路器開啟", "緊急", action);
            // 控制器已按模擬時間執行 5 秒連續判定，避免加速時在伺服器再延遲一次。
            if (Good("DEVIATION") is double deviation)
                Evaluate(now, "DEVIATION", "LT-101A/B/C", deviation == 1, "水位傳送器偏差或失效", "中", "通知儀控人員檢查傳送器");

            bool stopped = fuel == 1 || turbine == 1 || breaker == 0;
            foreach (var limit in Limits)
            {
                // 斷線不代表恢復。超出量程的值仍需檢查是否超過警報門檻。
                if (!map.TryGetValue(limit.Tag, out var r) || r.Quality == Quality.Bad || r.Value is not double v || !double.IsFinite(v)) continue;
                string key = limit.Tag + (limit.High ? ".H" : ".L");
                decimal deadband = ((decimal)r.Max - (decimal)r.Min) / 100;
                decimal threshold = settings[key].Value;
                decimal excess = limit.High ? (decimal)v - threshold : threshold - (decimal)v;
                bool triggered = Active(key) ? excess > -deadband : excess >= 0;
                if (limit.Tag == "PT-104")
                {
                    // 保留跳機前既有警報與燃氣低壓首出。潤滑油低壓仍需處理，永不抑制。
                    bool suppress = stopped && Good("FIRST_OUT") is double first && first != 8 && triggered && !Active(key);
                    if (suppress && !gasSuppressed) Enqueue("PT-104.SUPPRESSED", now, "停機後燃氣低壓抑制", null);
                    gasSuppressed = suppress;
                    if (suppress) continue;
                }
                Evaluate(now, key, r.Tag, triggered, limit.Message, limit.Priority, limit.Action);
            }
            lastUpdate = clock.GetUtcNow();
        }
    }

    void Communication(DateTimeOffset now, int station, bool received)
    {
        if (received) lastReply[station] = now;
        else if (!lastReply.ContainsKey(station)) lastReply[station] = now.AddSeconds(-1);
        var tag = $"COMM_{station}";
        // 一秒取樣一次，啟動時若從未收過封包，連續第三次失敗即告警。
        failures[station] = received ? 0 : failures.GetValueOrDefault(station) + 1;
        if (!received && failures[station] < 3 && now - lastReply[station] < TimeSpan.FromSeconds(3)) return;
        Evaluate(now, tag, tag, !received, $"控制器 {station} 通訊失效", "緊急", "改用緊急操作盤監視，檢查網路");
    }


    void Rejections(DateTimeOffset now, int station, ushort current)
    {
        // 第一次讀到的累計次數只作基準。延後一輪判斷，等命令服務回讀並登記本地拒絕。
        if (pending.TryGetValue(station, out ushort observed))
        {
            var tag = $"REJECT_{station}";
            ushort previous = counters[station];
            int delta = unchecked((ushort)(observed - previous));
            if (observed < previous && previous != ushort.MaxValue) delta = 0; // 控制器重啟
            bool Matches((int station, ushort counter) x) => x.station == station &&
                x.counter != previous && unchecked((ushort)(x.counter - previous)) <= delta;
            bool external = delta > local.Count(Matches);
            Evaluate(now, tag, tag, external, $"控制器 {station} 拒絕未授權寫入", "緊急", "通知值班主管，檢查未授權寫入來源");
            local.RemoveWhere(Matches);
            counters[station] = observed;
        }
        else
        {
            counters[station] = current;
            // 已包含在首次基準內的本機回覆不能再抵銷重啟後同編號的拒絕。
            // 保留基準之後才發生的回覆，下一輪仍需比對。
            local.RemoveWhere(x => x.station == station && x.counter <= current);
        }
        pending[station] = current;
    }
}
