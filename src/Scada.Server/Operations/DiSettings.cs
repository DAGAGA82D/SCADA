using Microsoft.Data.Sqlite;
using Shared;

namespace Scada.Server.Operations;

public sealed partial class Sessions
{
    // 寫入時整批替換，採集執行緒不需等候登入或設定交易。
    volatile IReadOnlyList<DiSetting> diSettings = [];
    internal IReadOnlyList<DiSetting> DiSettings => diSettings;

    void LoadDiSettings(SqliteConnection db)
    {
        using var command = db.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS di_enabled(tag TEXT PRIMARY KEY);
            SELECT tag FROM di_enabled;
            """;
        using var reader = command.ExecuteReader();
        var enabled = new HashSet<string>();
        while (reader.Read()) enabled.Add(reader.GetString(0));
        DiSetting Point(int station, string tag, string name) => new(station, tag, name, enabled.Contains(tag));
        diSettings = [
            Point(1,"XS-101","主燃料跳脫（MFT）"), Point(1,"BS-101","爐膛有火焰"),
            Point(1,"FDF-101","送風機運轉"), Point(1,"IDF-101","引風機運轉"),
            Point(1,"BFP-101A","給水泵 A 運轉"), Point(1,"BFP-101B","給水泵 B 運轉"),
            Point(2,"XS-201","汽機跳脫"), Point(2,"LOP-201A","主潤滑油泵運轉"),
            Point(2,"LOP-201B","備用潤滑油泵運轉"), Point(3,"XS-301","發電機斷路器合閘"),
            Point(3,"XS-302","發電機保護動作")
        ];
    }

    internal int ConfigureDi(HttpContext context, DiSelection request)
    {
        lock (gate)
        {
            var role = Role(context);
            string action = $"DI 警報選擇 PLC {request.Station}";
            if (role != "Engineer")
            {
                Log(context, action, "權限不足");
                return role == null ? 401 : 403;
            }
            var points = diSettings.Where(p => p.Station == request.Station).ToArray();
            if (points.Length == 0 || request.Tags == null || request.Tags.Length > points.Length ||
                request.Tags.Distinct().Count() != request.Tags.Length ||
                request.Tags.Any(tag => !points.Any(p => p.Tag == tag)))
            {
                Log(context, action, "點位無效");
                return 400;
            }

            var next = diSettings.Select(p => p.Station != request.Station ? p :
                p with { Enabled = request.Tags.Contains(p.Tag) }).ToArray();
            using var db = Open();
            using var tx = db.BeginTransaction();
            foreach (var p in next.Except(diSettings))
            {
                using var sql = db.CreateCommand();
                sql.Transaction = tx;
                sql.CommandText = p.Enabled ? "INSERT INTO di_enabled(tag) VALUES($tag)"
                                            : "DELETE FROM di_enabled WHERE tag=$tag";
                sql.Parameters.AddWithValue("$tag", p.Tag);
                sql.ExecuteNonQuery();
            }
            var previous = string.Join(",", points.Where(p => p.Enabled).Select(p => p.Tag));
            var current = string.Join(",", request.Tags);
            WriteAudit(db, tx, role, role, action, $"成功 [{previous}] → [{current}]", null, null, null);
            tx.Commit();
            diSettings = next;
            return 204;
        }
    }
}
