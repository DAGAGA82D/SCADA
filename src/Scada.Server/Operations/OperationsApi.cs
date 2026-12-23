using Scada.Server.Access;
using Scada.Server.Alarms;
using Shared;

namespace Scada.Server.Operations;

public static class OperationsApi
{
    public static void AddOperations(this IServiceCollection services, string folder)
    {
        services.AddSingleton(new Sessions(folder));
        services.AddSingleton<CommandService>();
    }

    public static void MapOperations(this WebApplication app)
    {
        app.MapPost("/api/login", (LoginRequest request, Sessions sessions) =>
        {
            var ticket = sessions.Login(request);
            return ticket == null ? Results.Unauthorized() : Results.Ok(ticket);
        });
        app.MapPost("/api/accounts/{username}/{operation:regex(^(reset|unlock)$)}",
            (HttpContext context, Sessions sessions, string username, string operation) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var (status, password) = sessions.Manage(context, username, operation == "reset");
            if (status != 200) return Results.StatusCode(status);
            return password == null ? Results.NoContent() : Results.Json(password);
        });
        app.MapPost("/api/password/{step:regex(^(prepare|confirm|cancel)$)}",
            (HttpContext context, Sessions sessions, string step, PasswordInput request) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var (status, password) = sessions.ChangePassword(context, step, request.Password);
            return password == null ? Results.StatusCode(status) : Results.Json(password);
        });
        app.MapPost("/api/recovery/{step:regex(^(enroll|prepare|confirm)$)}",
            (HttpContext context, Sessions sessions, string step, RecoveryInput request) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return sessions.Recover(context, step, request);
        });
        app.MapPost("/api/logout", (HttpContext context, Sessions sessions) =>
        {
            sessions.Logout(context);
            return Results.NoContent();
        });
        app.MapGet("/api/audit", (HttpContext context, Sessions sessions) =>
        {
            var role = sessions.Role(context);
            if (role is "Supervisor" or "Engineer") return Results.Ok(sessions.Recent());
            sessions.Log(context, "查閱稽核", "拒絕");
            return Results.StatusCode(role == null ? 401 : 403);
        });
        app.MapPost("/api/commands", (HttpContext context, CommandRequest request,
            Sessions sessions, LiveState state, CommandService service, AlarmEngine alarms) =>
        {
            var (status, result) = service.Execute(context, request, sessions, state, alarms);
            return Results.Json(result, statusCode: status);
        });
    }
}

public record PasswordInput(string? Password);
