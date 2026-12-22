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

    // 稽核先成功落盤，才讓操作員看到狀態改變。
    void Change(string key, DateTimeOffset time, string reason, AlarmItem? item)
    {
        journal.Write(key, time, reason, item);
        if (item == null) alarms.Remove(key);
        else alarms[key] = item;
    }

    void Expire(DateTimeOffset now)
    {
        foreach (var (key, item) in alarms.Where(x => x.Value.ShelvedUntil <= now).ToArray())
            Change(key, now, "擱置到期", item with { ShelvedUntil = null });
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
            Change(key, now, "發生", item);
        }
        else if (previous != null)
        {
            Change(key, now, "恢復", previous.State == Acked ? null : previous with { State = Cleared });
        }
    }
}
