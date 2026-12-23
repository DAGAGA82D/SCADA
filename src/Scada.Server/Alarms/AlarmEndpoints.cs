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
                    sessions.LogAs(role, label, "準備執行");
                    // 等待稽核寫入時，登入可能已失效，或畫面已放棄並顯示「結果未知」，這時不可再執行。
                    int? cancelled = sessions.Role(context) != role ? 401 :
                        context.RequestAborted.IsCancellationRequested ? 409 : null;
                    if (cancelled is int code)
                    {
                        sessions.LogAs(role, label, $"{code} 登入失效或要求已取消，未執行");
                        return Results.StatusCode(code);
                    }
                    bool ok = action == "ack" ? alarms.Ack(request.Id) : alarms.Shelve(request.Id, request.Minutes);
                    sessions.LogAs(role, label, ok ? "成功" : "拒絕");
                    return ok ? Results.NoContent() : Results.BadRequest();
                }
                catch (SqliteException) { return Results.StatusCode(503); }
            });
        }
    }
}
