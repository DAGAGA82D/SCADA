using Microsoft.Data.Sqlite;
using Scada.Server.Operations;
using Shared;

namespace Scada.Server.Alarms;

public static class LimitEndpoints
{
    public static void MapLimits(this WebApplication app)
    {
        app.MapGet("/api/limits", (HttpContext context, Sessions sessions, AlarmEngine alarms) =>
        {
            var role = sessions.Role(context);
            if (role == "Engineer") return Results.Ok(alarms.Settings());
            sessions.Log(context, "查閱警報定值", "拒絕");
            return Results.StatusCode(role == null ? 401 : 403);
        });
        app.MapPost("/api/limits", (HttpContext context, LimitRequest request, Sessions sessions, AlarmEngine alarms) =>
            Results.StatusCode(alarms.Configure(context, sessions, request)));
    }
}

public sealed partial class AlarmEngine
{
    readonly Dictionary<string,LimitSetting> settings = new();
    string settingsDb = "";

    // 量程依 docs/reference/tags.md。僅 SCADA 警報可調，不下傳 PLC。
    static (decimal Min,decimal Max,string Unit) Range(string tag) => tag switch
    {
        "LT-101" => (-400,400,"mm"),
        "PT-102" => (0,16,"MPa"),
        "TT-102" => (0,600,"°C"),
        "PT-103" => (-4000,4000,"Pa"),
        "AT-101" => (0,25,"%"),
        "PT-104" => (0,500,"kPa"),
        "PT-201" => (0,110,"kPa"),
        "PT-202" => (0,0.4m,"MPa"),
        "VT-201" => (0,400,"µm"),
        "TT-201" => (0,150,"°C"),
        "TT-301" => (0,180,"°C"),
        _ => throw new ArgumentException(tag)
    };

    void LoadSettings(string folder)
    {
        foreach (var limit in Limits)
        {
            var (min,max,unit) = Range(limit.Tag);
            string key = limit.Tag + (limit.High ? ".H" : ".L");
            settings.Add(key, new(key, limit.Message, limit.Threshold, limit.Threshold, min, max, unit));
        }
        settingsDb = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(folder, "operations.db"), Pooling = false, DefaultTimeout = 1
        }.ToString();
        using var db = new SqliteConnection(settingsDb);
        db.Open();
        using var sql = db.CreateCommand();
        sql.CommandText = """
            CREATE TABLE IF NOT EXISTS alarm_limits(key TEXT PRIMARY KEY, value TEXT NOT NULL);
            SELECT key,value FROM alarm_limits;
            """;
        using var rows = sql.ExecuteReader();
        while (rows.Read())
        {
            string key = rows.GetString(0);
            settings[key] = settings[key] with { Value = rows.GetDecimal(1) };
        }
    }

    internal LimitSetting[] Settings()
    {
        lock (gate) return settings.Values.ToArray();
    }

    internal int Configure(HttpContext context, Sessions sessions, LimitRequest request)
    {
        string? role = sessions.Role(context);
        string key = request.Key ?? "";
        LimitSetting? item;
        lock (gate) settings.TryGetValue(key, out item);
        int status = role != "Engineer" ? (role == null ? 401 : 403) : Apply(role, key, item, request.Value);
        // 拒絕紀錄在警報鎖外寫入。若拿著鎖等資料庫，未登入的要求就能讓警報判斷停住。
        if (status != 200)
            sessions.LogAs(role, LimitAction(key, item, request.Value), $"{status} 拒絕", key, (double?)item?.Value, (double?)request.Value);
        return status;
    }

    static string LimitAction(string key, LimitSetting? item, decimal? value) => $"警報定值 {key}  {item?.Value} → {value}";

    int Apply(string role, string key, LimitSetting? item, decimal? requested)
    {
        lock (gate)
        {
            if (item == null || requested is not decimal value || value < item.Min || value > item.Max) return 400;
            item = settings[key]; // 以鎖內的最新值為準
            string action = LimitAction(key, item, value);
            bool high = key.EndsWith(".H", StringComparison.Ordinal);
            decimal band = (item.Max - item.Min) / 100;
            // 須留出 1% 恢復死區，且雙限不能同時成立。
            if (high ? value < item.Min + band : value > item.Max - band) return 400;
            if (settings.TryGetValue(key[..^1] + (high ? "L" : "H"), out var other)
                && (high ? value - other.Value : other.Value - value) < band) return 400;

            // 設定值及成功稽核共用同一交易。任一寫入失敗，不套用新值。
            using var db = new SqliteConnection(settingsDb);
            db.Open();
            using var transaction = db.BeginTransaction();
            using var sql = db.CreateCommand();
            sql.Transaction = transaction;
            sql.CommandText = """
                INSERT INTO alarm_limits(key,value) VALUES($key,$value)
                ON CONFLICT(key) DO UPDATE SET value=excluded.value;
                INSERT INTO audit(utc,username,role,action,result,tag,oldValue,newValue)
                VALUES($time,$role,$role,$action,'200 成功',$key,$old,$value);
                """;
            sql.Parameters.AddWithValue("$key", key);
            sql.Parameters.AddWithValue("$value", value);
            sql.Parameters.AddWithValue("$old", item.Value);
            sql.Parameters.AddWithValue("$role", role);
            sql.Parameters.AddWithValue("$time", clock.GetUtcNow().UtcTicks);
            sql.Parameters.AddWithValue("$action", action);
            sql.ExecuteNonQuery();
            transaction.Commit();
            settings[key] = item with { Value = value };
            return 200;
        }
    }
}
