using Microsoft.Data.Sqlite;
using Scada.Server.Storage;
using Shared;

namespace Scada.Server.Operations;

public static class DiEndpoints
{
    public static void MapDigitalInputs(this WebApplication app)
    {
        app.MapGet("/api/di/settings", (Sessions sessions) => sessions.DiSettings);
        app.MapPost("/api/di/settings", (HttpContext context, DiSelection request, Sessions sessions) =>
        {
            try { return Results.StatusCode(sessions.ConfigureDi(context, request)); }
            catch (SqliteException) { return Results.StatusCode(503); }
        });
        app.MapGet("/api/di/events", (DateTimeOffset from, DateTimeOffset to, int? station, bool? alarmOnly,
            DiJournal journal) =>
        {
            if (from > to || station is < 1 or > 3) return Results.BadRequest();
            try { return Results.Ok(journal.Query(from, to, station, alarmOnly ?? false)); }
            catch (SqliteException) { return Results.StatusCode(503); }
        });
    }
}
