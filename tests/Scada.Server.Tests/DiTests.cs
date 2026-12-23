using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Scada.Server.Operations;
using Scada.Server.Storage;
using Shared;

namespace Scada.Server.Tests;

public sealed class DiTests : IDisposable
{
    readonly string folder = Directory.CreateTempSubdirectory().FullName;
    public void Dispose() => Directory.Delete(folder, true);

    [Fact]
    public void BadMissingAndStaleInputsDoNotGenerateTransitions()
    {
        var journal = new DiJournal(folder);
        var settings = new[] { new DiSetting(3, "XS-301", "合閘", true) };
        var t = DateTimeOffset.UtcNow;
        DiEvent[] Read(int second, double? number, Quality quality = Quality.Good)
        {
            Reading[] readings = number == null ? [] : [new("XS-301",3,number,"",quality,0,1)];
            return journal.Detect(new Snapshot(t.AddSeconds(second), readings), settings);
        }

        Assert.Empty(Read(0, 1));
        Assert.Empty(Read(1, 0, Quality.Bad));
        Assert.Empty(Read(2, 0));
        Assert.Empty(Read(3, null));
        Assert.Empty(Read(4, 1));
        Assert.Empty(Read(5, 2));
        Assert.Empty(Read(6, 0));
        Assert.Empty(Read(9, 1));
        Assert.Empty(Read(8, 0));
        Assert.Empty(Read(10, 1));
        Assert.False(Assert.Single(Read(11, 0)).Active);
    }

    [Fact]
    public void InputAtWrongStationBreaksContinuityAndSameInstantQueryIncludesBothEdges()
    {
        var journal = new DiJournal(folder);
        var settings = new[] { new DiSetting(3, "XS-301", "合閘", true) };
        var start = DateTimeOffset.UtcNow;
        DiEvent[] Read(int second, int station, int value) =>
            journal.Detect(new Snapshot(start.AddSeconds(second),
                [new("XS-301", station, value, "", Quality.Good, 0, 1)]), settings);
        Assert.Empty(Read(0, 3, 1));
        Assert.Empty(Read(1, 1, 0));
        Assert.Empty(Read(2, 3, 0));
        journal.Append(Read(3, 3, 1));
        var instant = start.AddSeconds(3);
        Assert.True(Assert.Single(journal.Query(instant, instant, 3, true)).Active);
        Assert.Empty(journal.Query(start, instant.AddTicks(-1), 3, true));
    }

    [Fact]
    public async Task StationSettingsAndEventsAreAuditedFilteredAndPersistent()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0));
        var sessions = new Sessions(folder);
        var journal = new DiJournal(folder);
        builder.Services.AddSingleton(sessions);
        builder.Services.AddSingleton(journal);
        await using var app = builder.Build();
        app.MapDigitalInputs();
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        void Login(string role)
        {
            var line = File.ReadLines(Path.Combine(folder,"accounts.txt")).Single(x => x.StartsWith(role + "\t"));
            var token = sessions.Login(new LoginRequest(role, line.Split('\t')[1]))!.Token;
            client.DefaultRequestHeaders.Authorization = new("Bearer", token);
        }
        async Task<HttpStatusCode> Set(int station, params string[] tags)
        {
            using var response = await client.PostAsJsonAsync("/api/di/settings", new DiSelection(station, tags));
            return response.StatusCode;
        }

        Assert.Equal(11, (await client.GetFromJsonAsync<DiSetting[]>("/api/di/settings"))!.Length);
        Assert.Equal(HttpStatusCode.Unauthorized, await Set(1,"XS-101"));
        Login("Supervisor");
        Assert.Equal(HttpStatusCode.Forbidden, await Set(1,"XS-101"));
        Login("Engineer");
        Assert.Equal(HttpStatusCode.BadRequest, await Set(1,"XS-201"));
        Assert.Equal(HttpStatusCode.BadRequest, await Set(1,"XS-101","XS-101"));
        Assert.Equal(HttpStatusCode.NoContent, await Set(1,"XS-101"));
        Assert.Equal(HttpStatusCode.NoContent, await Set(3,"XS-301"));
        Assert.Contains(sessions.Recent(), a => a.Result.Contains("XS-101"));
        Assert.Contains(sessions.Recent(), a => a.Result.Contains("權限不足"));
        var t = new DateTimeOffset(2026,1,1,0,0,0,TimeSpan.FromHours(8));
        void Sample(int second, int value)
        {
            var snapshot = new Snapshot(t.AddSeconds(second), [
                new("XS-101",1,value,"",Quality.Good,0,1), new("XS-201",2,value,"",Quality.Good,0,1)
            ]);
            journal.Append(journal.Detect(snapshot, sessions.DiSettings));
        }
        Sample(0,0);
        Sample(1,1);
        Sample(2,0);
        Assert.Equal(HttpStatusCode.NoContent, await Set(1));
        Sample(3,1);
        var reloaded = new Sessions(folder);
        Assert.Equal("XS-301", Assert.Single(reloaded.DiSettings, x => x.Enabled).Tag);
        var all = new DiJournal(folder).Query(t,t.AddSeconds(3),null,false);
        Assert.Equal(6, all.Length);
        Assert.False(all[0].Alarm);
        string uri = "/api/di/events?from=" + Uri.EscapeDataString(t.ToString("O")) +
            "&to=" + Uri.EscapeDataString(t.AddSeconds(2).ToString("O"));
        var alarms = await client.GetFromJsonAsync<DiEvent[]>(uri+"&alarmOnly=true");
        Assert.Collection(alarms!, e => Assert.False(e.Active), e => Assert.True(e.Active));
        Assert.All(alarms!, e => Assert.Equal("XS-101", e.Tag));
        Assert.Empty((await client.GetFromJsonAsync<DiEvent[]>(uri+"&alarmOnly=true&station=2"))!);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync(uri+"&station=4")).StatusCode);
    }
}
