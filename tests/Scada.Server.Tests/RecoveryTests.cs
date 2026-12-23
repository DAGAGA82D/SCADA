using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Data.Sqlite;
using Scada.Server.Access;
using Scada.Server.Alarms;
using Scada.Server.Operations;
using Shared;

namespace Scada.Server.Tests;

public sealed class RecoveryTests : IAsyncLifetime
{
    sealed record Offer(string Id, string Code, string? Password);
    sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    readonly string folder = Directory.CreateTempSubdirectory().FullName;
    readonly TestClock clock = new();
    WebApplication app = null!;
    Sessions sessions = null!;
    HttpClient client = null!;

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0));
        sessions = new Sessions(folder, clock);
        builder.Services.AddSingleton(sessions);
        builder.Services.AddSingleton<CommandService>();
        builder.Services.AddSingleton(new AlarmEngine(folder));
        builder.Services.AddSingleton(new LiveState());
        app = builder.Build();
        app.MapOperations();
        await app.StartAsync();
        client = new HttpClient { BaseAddress = new Uri(app.Urls.Single() + "/api/recovery/") };
    }

    public async Task DisposeAsync()
    {
        client.Dispose();
        await app.DisposeAsync();
        Directory.Delete(folder, true);
    }

    LoginRequest Account(string role = "Engineer")
    {
        var line = File.ReadLines(Path.Combine(folder, "accounts.txt")).Single(l => l.StartsWith(role + "\t"));
        return new(role, line.Split('\t')[1]);
    }

    string SignIn(string role = "Engineer") => sessions.Login(Account(role))!.Token;

    async Task<HttpResponseMessage> Post(string step, object body, HttpStatusCode expected, string? token = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, step) { Content = JsonContent.Create(body) };
        if (token != null) request.Headers.Authorization = new("Bearer", token);
        var response = await client.SendAsync(request);
        Assert.Equal(expected, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        return response;
    }

    async Task<Offer> Begin(string step, object body, string? token = null)
    {
        using var response = await Post(step, body, HttpStatusCode.OK, token);
        var offer = await response.Content.ReadFromJsonAsync<Offer>();
        Assert.NotNull(offer);
        Assert.False(string.IsNullOrEmpty(offer.Id));
        Assert.False(string.IsNullOrEmpty(offer.Code));
        Assert.True(step == "enroll" ? offer.Password == null : !string.IsNullOrEmpty(offer.Password));
        return offer;
    }

    async Task<string> Enroll()
    {
        var token = SignIn();
        var offer = await Begin("enroll", new { Account().Password }, token);
        await Post("confirm", offer, HttpStatusCode.NoContent, token);
        return offer.Code;
    }

    [Fact]
    public async Task EnrollmentRequiresCurrentPasswordAndSameEngineerSession()
    {
        var body = new { Account().Password };
        await Post("prepare", new { code = "not-enrolled" }, HttpStatusCode.BadRequest);
        await Post("enroll", body, HttpStatusCode.Unauthorized);
        await Post("enroll", body, HttpStatusCode.Forbidden, SignIn("Supervisor"));
        var token = SignIn();
        await Post("enroll", new { password = "wrong" }, HttpStatusCode.BadRequest, token);
        var offer = await Begin("enroll", body, token);
        await Post("confirm", offer, HttpStatusCode.Unauthorized);
        await Post("confirm", offer, HttpStatusCode.Forbidden, SignIn());
        await Post("confirm", offer, HttpStatusCode.NoContent, token);
        await Post("confirm", offer, HttpStatusCode.Conflict, token);
    }

    [Fact]
    public async Task NewEnrollmentSupersedesPendingRecoveryAndRequiresUnexpiredLogin()
    {
        var token = SignIn();
        var code = await Enroll();
        clock.Now = clock.Now.AddHours(8).AddMinutes(-1);
        var recovery = await Begin("prepare", new { code });
        var replacement = await Begin("enroll", new { Account().Password }, token);
        await Post("confirm", recovery, HttpStatusCode.Conflict);
        clock.Now = clock.Now.AddMinutes(1);
        await Post("confirm", replacement, HttpStatusCode.Unauthorized, token);
        await Begin("prepare", new { code });
    }

    [Fact]
    public async Task RestartDropsPendingRecoveryAndSuccessfulRecoveryClearsLoginDelay()
    {
        var code = await Enroll();
        var before = await Begin("prepare", new { code });
        client.Dispose();
        await app.DisposeAsync();
        await InitializeAsync();
        await Post("confirm", before, HttpStatusCode.Conflict);
        var original = Account();
        for (int i = 0; i < 5; i++)
            Assert.Null(sessions.Login(original with { Password = "wrong" }));
        Assert.Null(sessions.Login(original));
        var next = await Begin("prepare", new { code });
        await Post("confirm", next, HttpStatusCode.NoContent);
        Assert.NotNull(sessions.Login(original with { Password = next.Password! }));
    }

    [Fact]
    public async Task RecoveryRequiresBothNewSecretsAndRotatesCodeWithPassword()
    {
        var token = SignIn();
        var code = await Enroll();
        var offer = await Begin("prepare", new { code });
        await Post("confirm", offer with { Password = "wrong" }, HttpStatusCode.BadRequest);
        await Post("confirm", offer with { Code = "wrong" }, HttpStatusCode.BadRequest);
        Assert.NotNull(sessions.Login(Account()));
        await Post("confirm", offer, HttpStatusCode.NoContent);
        await Post("confirm", offer, HttpStatusCode.Conflict);
        await Post("enroll", new { offer.Password }, HttpStatusCode.Unauthorized, token);
        await Post("prepare", new { code }, HttpStatusCode.BadRequest);
        Assert.Null(sessions.Login(Account()));
        Assert.NotNull(sessions.Login(new LoginRequest("Engineer", offer.Password!)));
        await Begin("prepare", new { offer.Code });
        string[] secrets = [code, offer.Code, offer.Password!, Account().Password];
        // 即使測試失敗也不把原始稽核內容或機密輸出到測試報告。
        var leaked = sessions.Recent().Any(row => secrets.Any(row.ToString().Contains));
        Assert.False(leaked);
    }

    [Fact]
    public async Task AuditFailureRollsBackBothPasswordAndRecoveryCode()
    {
        var original = await Enroll();
        var offer = await Begin("prepare", new { code = original });
        using var db = new SqliteConnection($"Data Source={Path.Combine(folder, "operations.db")};Pooling=False");
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            CREATE TRIGGER stopAudit BEFORE INSERT ON audit
            BEGIN SELECT RAISE(ABORT, 'test audit failure'); END;
            """;
        command.ExecuteNonQuery();
        var request = new RecoveryInput(offer.Id, offer.Code, offer.Password);
        Assert.Throws<SqliteException>(() => sessions.Recover(new Microsoft.AspNetCore.Http.DefaultHttpContext(), "confirm", request));
        command.CommandText = "DROP TRIGGER stopAudit";
        command.ExecuteNonQuery();
        Assert.NotNull(sessions.Login(Account()));
        await Begin("prepare", new { code = original });
        await Post("confirm", offer, HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task RecoveryExpiresAtFiveMinutesWithoutInvalidatingOriginalCode()
    {
        var code = await Enroll();
        var offer = await Begin("prepare", new { code });
        clock.Now = clock.Now.AddMinutes(5);
        await Post("confirm", offer, HttpStatusCode.Conflict);
        Assert.NotNull(sessions.Login(Account()));
        await Begin("prepare", new { code });
    }

    [Fact]
    public async Task RecoveryLockSurvivesRestartWithoutBlockingNormalLogin()
    {
        var code = await Enroll();
        for (int i = 1; i <= 5; i++)
            await Post("prepare", new { code = "wrong" }, i == 5 ? HttpStatusCode.TooManyRequests : HttpStatusCode.BadRequest);
        client.Dispose();
        await app.DisposeAsync();
        await InitializeAsync();
        Assert.NotNull(sessions.Login(Account()));
        clock.Now = clock.Now.AddMinutes(15).AddTicks(-1);
        await Post("prepare", new { code }, HttpStatusCode.TooManyRequests);
        clock.Now = clock.Now.AddTicks(1);
        await Begin("prepare", new { code });
    }
}
