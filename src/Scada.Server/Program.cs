using System.Net;
using Scada.Server.Access;
using Scada.Server.Acquisition;
using Scada.Server.Storage;
using Scada.Server.Alarms;
using Scada.Server.Operations;
using Shared;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 15030));
builder.Services.AddSignalR();
builder.Services.AddSingleton<Collector>();
builder.Services.AddSingleton<LiveState>();
var folder = builder.Configuration["HistoryDirectory"] ??
    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ScadaDemo");
Directory.CreateDirectory(folder);
builder.Services.AddSingleton(_ => new History(Path.Combine(folder, "history.db")));
builder.Services.AddSingleton(_ => new AlarmEngine(folder));
builder.Services.AddOperations(folder);
builder.Services.AddSingleton(_ => new DiJournal(folder));
builder.Services.AddHostedService<LiveWorker>();

var app = builder.Build();
app.MapHub<LiveHub>("/live");
app.MapEnergyReports();
app.MapGet("/api/latest", (LiveState state) =>
    state.Fresh(DateTimeOffset.UtcNow) is { } sample ? Results.Ok(sample) : Results.StatusCode(503));
app.MapGet("/api/history/{tag}", (string tag, int? minutes, int? limit, History history, LiveState state) =>
{
    if (minutes is < 1 or > 1440 || limit is < 1 or > 10000) return Results.BadRequest();
    if (!state.StorageAvailable) return Results.StatusCode(503);
    if (state.Latest?.Readings.Any(r => r.Tag == tag) != true) return Results.NotFound();
    return Results.Ok(history.Query(tag, DateTimeOffset.UtcNow.AddMinutes(-(minutes ?? 30)), limit ?? 2000));
});
app.MapOperations();
app.MapDigitalInputs();
app.MapLimits();
app.MapGet("/api/alarms", (AlarmEngine alarms) => alarms.List());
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
        bool ok = action == "ack" ? alarms.Ack(request.Id) : alarms.Shelve(request.Id, request.Minutes);
        sessions.Log(context, label, ok ? "成功" : "拒絕");
        return ok ? Results.NoContent() : Results.BadRequest();
    });
}
app.Run();
