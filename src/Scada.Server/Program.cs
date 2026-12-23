using System.Net;
using Scada.Server.Access;
using Scada.Server.Acquisition;
using Scada.Server.Storage;
using Scada.Server.Alarms;
using Scada.Server.Operations;
using Shared;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(options =>
{
    options.Listen(IPAddress.Loopback, 15030);
    options.Limits.MaxRequestBodySize = BrowserGuard.MaxBodyBytes;
});
// 寫在程式裡，從任何資料夾啟動都有效。只接受本機名稱，防止外部網域改指向本機來冒充。
builder.Configuration.AddInMemoryCollection([new("AllowedHosts", "127.0.0.1;localhost")]);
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
// 啟動腳本用 --StopEventName 指定具名事件，之後就能通知伺服器正常停止。沒有指定時功能不啟用。
if (builder.Configuration["StopEventName"] is { Length: > 0 } stopEvent)
    builder.Services.AddHostedService(services =>
        new StopSignal(stopEvent, services.GetRequiredService<IHostApplicationLifetime>()));

var app = builder.Build();
app.UseBrowserGuard();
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
app.MapAlarms();
app.Run();
