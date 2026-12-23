using Microsoft.Data.Sqlite;
using Shared;

namespace Scada.Server.Alarms;

public sealed partial class AlarmEngine
{
    const string Unacked = "未確認", Acked = "已確認", Cleared = "已恢復但未確認";
    readonly object gate = new();
    readonly AlarmJournal journal;
    readonly Dictionary<string,AlarmItem> alarms;
    readonly TimeProvider clock;

    public AlarmEngine(string folder) : this(folder, TimeProvider.System) { }

    internal AlarmEngine(string folder, TimeProvider clock)
    {
        this.clock = clock;
        journal = new AlarmJournal(folder);
        alarms = journal.Restore();
        LoadSettings(folder);
    }

    // 警報資料庫暫時寫不進去時，變動依序留在這裡，下次更新再補寫。
    readonly Queue<(string Key, DateTimeOffset Time, string Reason, AlarmItem? Item)> unsaved = new();
    DateTimeOffset? lastUpdate;

    // 超過 3 秒沒有成功判斷警報時，清單不可信，查詢端必須回報失效而不是「沒有警報」。
    public bool IsCurrent
    {
        get
        {
            // 尚未判斷過時 age 為 null，比較結果是 false。負值表示系統時鐘被往回調，同樣不可信。
            lock (gate)
            {
                var age = clock.GetUtcNow() - lastUpdate;
                return age >= TimeSpan.Zero && age < TimeSpan.FromSeconds(3);
            }
        }
    }

    // 大於 0 表示警報資料庫目前寫不進去，由 LiveWorker 寫入伺服器紀錄。
    public int UnsavedCount { get { lock (gate) return unsaved.Count; } }

    void SaveBacklog()
    {
        while (unsaved.TryPeek(out var entry))
        {
            journal.Write(entry.Key, entry.Time, entry.Reason, entry.Item);
            unsaved.Dequeue(); // 寫入成功才移除
        }
    }

    // 系統偵測到的變動：操作員必須立刻看到，因此先更新清單，寫入失敗就排隊補寫。
    void Record(string key, DateTimeOffset time, string reason, AlarmItem? item)
    {
        Apply(key, item);
        Enqueue(key, time, reason, item);
    }

    void Enqueue(string key, DateTimeOffset time, string reason, AlarmItem? item)
    {
        bool waiting = unsaved.Count > 0;
        unsaved.Enqueue((key, time, reason, item));
        if (waiting) return; // 前面還有沒寫完的，不逐筆等待逾時
        TrySaveBacklog();
    }

    void TrySaveBacklog()
    {
        try { SaveBacklog(); }
        catch (SqliteException error)
        {
            System.Diagnostics.Trace.TraceError($"警報紀錄寫入失敗，{unsaved.Count} 筆待補寫：{error.Message}");
        }
    }

    // 伺服器正常停止時呼叫。之後不會再有下一次更新，這是補寫的最後機會。
    public void SaveUnsaved()
    {
        lock (gate) TrySaveBacklog();
    }

    // 操作員的動作：先成功寫入紀錄才生效，失敗時由呼叫端回報。
    void Change(string key, DateTimeOffset time, string reason, AlarmItem? item)
    {
        SaveBacklog();
        journal.Write(key, time, reason, item);
        Apply(key, item);
    }

    void Apply(string key, AlarmItem? item)
    {
        if (item == null) alarms.Remove(key);
        else alarms[key] = item;
    }

    void Expire(DateTimeOffset now)
    {
        foreach (var (key, item) in alarms.Where(x => x.Value.ShelvedUntil <= now).ToArray())
            Record(key, now, "擱置到期", item with { ShelvedUntil = null });
    }

    public AlarmItem[] List()
    {
        lock (gate)
        {
            Expire(clock.GetUtcNow());
            return alarms.Values.OrderBy(a => a.ShelvedUntil != null)
                .ThenBy(a => a.Priority switch { "緊急" => 0, "高" => 1, _ => 2 })
                .ThenByDescending(a => a.RaisedAt).ToArray();
        }
    }

    public bool Ack(string id)
    {
        lock (gate)
        {
            var now = clock.GetUtcNow();
            Expire(now);
            var (key, item) = alarms.FirstOrDefault(x => x.Value.Id == id);
            if (item == null || item.State == Acked) return false;
            Change(key, now, "確認", item.State == Cleared ? null : item with { State = Acked });
            return true;
        }
    }

    public bool Shelve(string id, int minutes)
    {
        if (minutes is < 1 or > 480) return false;
        lock (gate)
        {
            var now = clock.GetUtcNow();
            Expire(now);
            var (key, item) = alarms.FirstOrDefault(x => x.Value.Id == id);
            if (item == null || item.ShelvedUntil != null) return false;
            Change(key, now, "擱置", item with { ShelvedUntil = now.AddMinutes(minutes) });
            return true;
        }
    }

    bool Active(string key) => alarms.TryGetValue(key, out var alarm) && alarm.State != Cleared;

    // 已恢復但尚未確認時若再次異常，重新產生識別碼，避免舊畫面誤確認。
    void Evaluate(DateTimeOffset now, string key, string tag, bool triggered, string message, string priority, string action)
    {
        alarms.TryGetValue(key, out var previous);
        if (triggered == Active(key)) return;
        if (triggered)
        {
            var item = new AlarmItem(Guid.NewGuid().ToString("N"), tag, message, priority,
                action, Unacked, now, previous?.ShelvedUntil);
            Record(key, now, "發生", item);
        }
        else if (previous != null)
        {
            Record(key, now, "恢復", previous.State == Acked ? null : previous with { State = Cleared });
        }
    }
}
