using Microsoft.Data.Sqlite;
using Scada.Server.Operations;
using Shared;

namespace Scada.Server.Alarms;

public static class AlarmEndpoints
{
    public static void MapAlarms(this WebApplication app)
    {
        app.MapGet("/api/alarms", (AlarmEngine alarms) =>
            alarms.IsCurrent ? Results.Ok(alarms.List()) : Results.StatusCode(503));
        foreach (var action in new[] { "ack", "shelve" })
        {
            app.MapPost("/api/alarms/" + action, (HttpContext context, AlarmRequest request, Sessions sessions, AlarmEngine alarms) =>
            {
                string? role = sessions.Role(context);
                bool allowed = role == "Supervisor" || (action == "ack" && role == "Operator");
                string label = $"{action} {request.Id} {request.Minutes}";
                if (!allowed)
                {
                    sessions.Log(context, label, "權限不足");
                    return Results.StatusCode(role == null ? 401 : 403);
                }
                try
                {
                    // 先留下是誰要做什麼，再改變警報。之後任何一步失敗，都查得到操作者。
                    sessions.Log(context, label, "準備執行");
                    bool ok = action == "ack" ? alarms.Ack(request.Id) : alarms.Shelve(request.Id, request.Minutes);
                    sessions.Log(context, label, ok ? "成功" : "拒絕");
                    return ok ? Results.NoContent() : Results.BadRequest();
                }
                catch (SqliteException) { return Results.StatusCode(503); }
            });
        }
    }
}
