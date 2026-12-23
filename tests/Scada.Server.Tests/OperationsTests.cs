using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using Scada.Server.Access;
using Scada.Server.Alarms;
using Scada.Server.Operations;
using Shared;

namespace Scada.Server.Tests;

public sealed class OperationsTests : IDisposable
{
    readonly string folder = Directory.CreateTempSubdirectory().FullName;
    public void Dispose() => Directory.Delete(folder, true);
    LoginRequest Account(string role)
    {
        var line = File.ReadLines(Path.Combine(folder, "accounts.txt")).Single(l => l.StartsWith(role + "\t"));
        return new(role, line.Split('\t')[1]);
    }

    sealed class TestClock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public void LoginDelayDoublesUpToEightSecondsAcrossRestartsAndResetsOnSuccess()
    {
        var clock = new TestClock();
        var sessions = new Sessions(folder, clock);
        var account = Account("Operator");
        var wrong = account with { Password = "wrong" };
        for (int i = 0; i < 4; i++) Assert.Null(sessions.Login(wrong));
        File.Delete(Path.Combine(folder, "accounts.txt"));
        foreach (int seconds in new[] { 1, 2, 4, 8, 8 })
        {
            Assert.Null(sessions.Login(wrong));
            sessions = new Sessions(folder, clock);
            clock.Now = clock.Now.AddSeconds(seconds).AddTicks(-1);
            Assert.Null(sessions.Login(account));
            Assert.Null(sessions.Login(wrong));
            clock.Now = clock.Now.AddTicks(1);
        }
        var login = Assert.IsType<LoginResult>(sessions.Login(account));
        for (int i = 0; i < 4; i++) Assert.Null(sessions.Login(wrong));
        Assert.NotNull(sessions.Login(account));
        var context = new DefaultHttpContext();
        context.Request.Headers.Authorization = "Bearer " + login.Token;
        Assert.Equal("Operator", sessions.Role(context));
        clock.Now = clock.Now.AddHours(8);
        Assert.Null(sessions.Role(context));
        Assert.DoesNotContain(sessions.Recent(), row => row.ToString().Contains(account.Password));
    }

    [Fact]
    public void ExistingFifteenMinuteLockKeepsItsOriginalDeadline()
    {
        var clock = new TestClock();
        _ = new Sessions(folder, clock);
        var account = Account("Engineer");
        using (var db = new SqliteConnection($"Data Source={Path.Combine(folder, "operations.db")};Pooling=False"))
        {
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = "UPDATE accounts SET lockedUntil=$until WHERE name='Engineer'";
            command.Parameters.AddWithValue("$until", clock.Now.AddMinutes(15).UtcTicks);
            Assert.Equal(1, command.ExecuteNonQuery());
        }
        var sessions = new Sessions(folder, clock);
        clock.Now = clock.Now.AddMinutes(15).AddTicks(-1);
        Assert.Null(sessions.Login(account));
        clock.Now = clock.Now.AddTicks(1);
        Assert.NotNull(sessions.Login(account));
    }

    [Fact]
    public async Task T10_T12_RejectAndAudit()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0));
        builder.Services.AddOperations(folder);
        builder.Services.AddSingleton(new AlarmEngine(folder));
        var state = new LiveState();
        builder.Services.AddSingleton(state);
        await using var app = builder.Build();
        app.MapOperations();
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        async Task SignIn(string role)
        {
            var response = await client.PostAsJsonAsync("/api/login", Account(role));
            var login = await response.Content.ReadFromJsonAsync<LoginResult>();
            client.DefaultRequestHeaders.Authorization = new("Bearer", login!.Token);
        }
        async Task<HttpStatusCode> Command(double value) =>
            (await client.PostAsJsonAsync("/api/commands", new CommandRequest("JIC-301.SP", value))).StatusCode;
        Assert.Equal(HttpStatusCode.Unauthorized, await Command(70));
        await SignIn("Observer");
        Assert.Equal(HttpStatusCode.Forbidden, await Command(70));
        await SignIn("Operator");
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/audit")).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, await Command(70));
        state.Latest = new(DateTimeOffset.UtcNow, [new("JIC-301.SP", 3, 100, "MW", Quality.Good, 30, 100)]);
        Assert.Equal(HttpStatusCode.BadRequest, await Command(1110));
        Assert.Equal(100, state.Latest.Readings[0].Value);
        await SignIn("Supervisor");
        var rows = await client.GetFromJsonAsync<AuditItem[]>("/api/audit");
        Assert.Contains(rows!, r => r.Role == "Observer" && r.Result.StartsWith("403"));
        Assert.Contains(rows!, r => r.Role == "Operator" && r.Result.StartsWith("400") && r.Action.Contains("1110"));
        await client.PostAsync("/api/logout", null);
        Assert.Equal(HttpStatusCode.Unauthorized, await Command(70));
    }

    [Fact]
    public async Task OnlyEngineerCanManageAccountsAndAllOldTokensAreRevoked()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0));
        builder.Services.AddOperations(folder);
        var account = Account("Operator"); // 啟動時已初始化
        builder.Services.AddSingleton(new AlarmEngine(folder));
        builder.Services.AddSingleton(new LiveState());
        await using var app = builder.Build();
        app.MapOperations();
        await app.StartAsync();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        var sessions = app.Services.GetRequiredService<Sessions>();
        DefaultHttpContext SignIn(LoginRequest request)
        {
            var context = new DefaultHttpContext();
            var result = Assert.IsType<LoginResult>(sessions.Login(request));
            context.Request.Headers.Authorization = "Bearer " + result.Token;
            client.DefaultRequestHeaders.Authorization = new("Bearer", result.Token);
            return context;
        }

        const string reset = "/api/accounts/Operator/reset";
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.PostAsync(reset, null)).StatusCode);
        var first = SignIn(account);
        var second = SignIn(account);
        SignIn(Account("Supervisor"));
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync(reset, null)).StatusCode);
        Assert.Equal("Operator", sessions.Role(first));
        for (int i = 0; i < 5; i++) sessions.Login(account with { Password = "" });
        Assert.Null(sessions.Login(account));
        SignIn(Account("Engineer"));
        Assert.Equal(HttpStatusCode.NoContent,
            (await client.PostAsync("/api/accounts/Operator/unlock", null)).StatusCode);
        Assert.Null(sessions.Role(first));
        Assert.Null(sessions.Role(second));
        var unlocked = SignIn(account);
        var engineer = SignIn(Account("Engineer"));
        var response = await client.PostAsync(reset, null);
        Assert.True(response.Headers.CacheControl!.NoStore);
        var password = Assert.IsType<string>(await response.Content.ReadFromJsonAsync<string>());
        Assert.Null(sessions.Role(unlocked));
        Assert.Null(sessions.Login(account));
        Assert.NotNull(sessions.Login(account with { Password = password }));
        Assert.Equal(account, Account("Operator"));
        Assert.Contains(sessions.Recent(), a => a.Role == "Engineer" && a.Action.Contains("重設密碼") && a.Action.Contains("Operator"));
        Assert.DoesNotContain(sessions.Recent(), a => a.ToString().Contains(password));
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync("/api/accounts/Engineer/reset", null)).StatusCode);
        Assert.Equal("Engineer", sessions.Role(engineer));

        Task<HttpResponseMessage> Step(string step, string value) =>
            client.PostAsJsonAsync("/api/password/" + step, new { Password = value });
        var original = Account("Engineer");
        SignIn(Account("Supervisor"));
        Assert.Equal(HttpStatusCode.Forbidden, (await Step("prepare", original.Password)).StatusCode);
        var other = SignIn(original);
        Assert.Equal(HttpStatusCode.BadRequest, (await Step("prepare", "wrong")).StatusCode);
        using var prepared = await Step("prepare", original.Password);
        Assert.True(prepared.Headers.CacheControl!.NoStore);
        var next = Assert.IsType<string>(await prepared.Content.ReadFromJsonAsync<string>());
        Assert.Equal(32, next.Length);
        Assert.NotNull(sessions.Login(original));
        Assert.Equal(HttpStatusCode.BadRequest, (await Step("confirm", original.Password)).StatusCode);
        Assert.NotNull(sessions.Login(original));
        var results = await Task.WhenAll(Step("confirm", next), Step("confirm", next));
        Assert.Single(results, r => r.StatusCode == HttpStatusCode.NoContent);
        Assert.Single(results, r => r.StatusCode == HttpStatusCode.Unauthorized);
        Assert.Null(sessions.Role(engineer));
        Assert.Null(sessions.Role(other));
        Assert.Null(sessions.Login(original));
        Assert.NotNull(sessions.Login(original with { Password = next }));
        Assert.Equal(original, Account("Engineer"));
        Assert.DoesNotContain(sessions.Recent(), a => a.ToString().Contains(next) || a.ToString().Contains(original.Password));
        Assert.Contains(sessions.Recent(), a => a.Action.Contains("confirm") && a.Result.Contains("成功"));
    }

    [Fact]
    public void PendingPasswordRequiresOriginalSessionAndExpiresOrCancelsWithoutChangingLogin()
    {
        var clock = new TestClock();
        var sessions = new Sessions(folder, clock);
        var original = Account("Engineer");
        DefaultHttpContext SignIn()
        {
            var context = new DefaultHttpContext();
            context.Request.Headers.Authorization = "Bearer " + Assert.IsType<LoginResult>(sessions.Login(original)).Token;
            return context;
        }
        var owner = SignIn();
        var other = SignIn();
        string Prepare() => Assert.IsType<string>(sessions.ChangePassword(owner, "prepare", original.Password).Password);
        var next = Prepare();
        Assert.Equal(409, sessions.ChangePassword(other, "confirm", next).Status);
        Assert.Equal(204, sessions.ChangePassword(owner, "cancel", null).Status);
        Assert.Equal(409, sessions.ChangePassword(owner, "confirm", next).Status);
        next = Prepare();
        clock.Now = clock.Now.AddMinutes(5);
        Assert.Equal(409, sessions.ChangePassword(owner, "confirm", next).Status);
        next = Prepare();
        var latest = Prepare();
        Assert.Equal(400, sessions.ChangePassword(owner, "confirm", next).Status);
        sessions = new Sessions(folder, clock);
        Assert.Equal(409, sessions.ChangePassword(SignIn(), "confirm", latest).Status);
        Assert.Null(sessions.Login(original with { Password = latest }));
        Assert.NotNull(sessions.Login(original));
    }

    // 停泵的指令值就是 0，因此漏填數值不能被當成 0 送出。
    [Theory]
    [InlineData("""{"tag":"BFP-101A"}""", false)]
    [InlineData("""{"tag":"BFP-101A","value":null}""", false)]
    [InlineData("""{"tag":"BFP-101A","value":0}""", true)]
    public async Task MissingValueIsRejectedAndAuditedButExplicitZeroIsSent(string json, bool sent)
    {
        using var controller = new TcpListener(IPAddress.Loopback, 0);
        controller.Start();
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0));
        builder.Services.AddOperations(folder);
        builder.Services.AddSingleton(new CommandService(((IPEndPoint)controller.LocalEndpoint).Port));
        builder.Services.AddSingleton(new AlarmEngine(folder));
        // 兩台泵都在運轉，連鎖條件允許停泵 A。
        builder.Services.AddSingleton(new LiveState { Latest = new(DateTimeOffset.UtcNow,
            [new("BFP-101A", 1, 1, "", Quality.Good, 0, 1), new("BFP-101B", 1, 1, "", Quality.Good, 0, 1)]) });
        await using var app = builder.Build();
        app.MapOperations();
        await app.StartAsync();
        var sessions = app.Services.GetRequiredService<Sessions>();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        client.DefaultRequestHeaders.Authorization = new("Bearer", sessions.Login(Account("Operator"))!.Token);

        var response = await client.PostAsync("/api/commands",
            new StringContent(json, System.Text.Encoding.UTF8, "application/json"));

        Assert.Equal(sent, controller.Pending()); // 控制器是否收到連線
        // 假控制器不回應，所以真的送出時結果為 504。
        Assert.Equal(sent ? HttpStatusCode.GatewayTimeout : HttpStatusCode.BadRequest, response.StatusCode);
        if (!sent) Assert.Contains(sessions.Recent(), r => r.Role == "Operator" &&
            r.Action.Contains("BFP-101A") && r.Result == "400 缺少要求值");
    }

    SqliteConnection OpenOperations()
    {
        var db = new SqliteConnection(new SqliteConnectionStringBuilder
            { DataSource = Path.Combine(folder, "operations.db"), Pooling = false }.ToString());
        db.Open();
        return db;
    }

    static void Run(SqliteConnection db, string text)
    {
        using var command = db.CreateCommand();
        command.CommandText = text;
        command.ExecuteNonQuery();
    }

    [Fact]
    public async Task CommandIsNotSentWhenReadingsExpireWhileWaitingForAudit()
    {
        using var controller = new TcpListener(IPAddress.Loopback, 0);
        controller.Start();
        var commands = new CommandService(((IPEndPoint)controller.LocalEndpoint).Port);
        var clock = new ObservedClock();
        var sessions = new Sessions(folder, clock);
        var context = new DefaultHttpContext();
        context.Request.Headers.Authorization = "Bearer " + sessions.Login(Account("Operator"))!.Token;
        var alarms = new AlarmEngine(folder);
        var state = new LiveState { Latest = new(DateTimeOffset.UtcNow,
            [new("JIC-301.SP", 3, 100, "MW", Quality.Good, 30, 100)]) };
        using var db = OpenOperations();
        Run(db, "BEGIN IMMEDIATE"); // 稽核寫不進去，指令停在「準備送出」
        int reads = clock.Reads;
        var task = Waiting.OnThread(() => commands.Execute(context, new("JIC-301.SP", 90), sessions, state, alarms));
        await clock.WaitForReads(reads + 2); // 檢查角色、寫稽核各讀一次時間
        await Task.Delay(3200);     // 超過讀值的 3 秒有效期限
        Run(db, "ROLLBACK");
        var (status, _) = await task;
        Assert.False(controller.Pending());
        Assert.Equal(503, status);
    }

    [Fact]
    public Task CommandIsNotSentWhenLoginExpiresAndAuditKeepsOperator() =>
        CheckCommandDuringAudit(cancel: false);

    [Fact]
    public Task CommandIsNotSentWhenRequestIsCancelledDuringAudit() =>
        CheckCommandDuringAudit(cancel: true);

    async Task CheckCommandDuringAudit(bool cancel)
    {
        using var controller = new TcpListener(IPAddress.Loopback, 0);
        controller.Start();
        var commands = new CommandService(((IPEndPoint)controller.LocalEndpoint).Port);
        var clock = new ObservedClock();
        var sessions = new Sessions(folder, clock);
        var alarms = new AlarmEngine(folder);
        var context = new DefaultHttpContext();
        using var cancellation = new CancellationTokenSource();
        context.RequestAborted = cancellation.Token;
        context.Request.Headers.Authorization = "Bearer " + sessions.Login(Account("Operator"))!.Token;
        var state = new LiveState { Latest = new(DateTimeOffset.UtcNow,
            [new("JIC-301.SP", 3, 100, "MW", Quality.Good, 30, 100)]) };
        using var db = OpenOperations();
        Run(db, "BEGIN IMMEDIATE");
        int reads = clock.Reads;
        var task = Waiting.OnThread(() => commands.Execute(context, new("JIC-301.SP", 90), sessions, state, alarms));
        await clock.WaitForReads(reads + 2); // 檢查角色、寫稽核各讀一次時間
        if (cancel) cancellation.Cancel();
        else clock.Now = clock.Now.AddHours(8); // 等待稽核期間登入到期
        Run(db, "ROLLBACK");
        var (status, _) = await task;
        Assert.Equal(cancel ? 409 : 401, status);
        Assert.False(controller.Pending());
        string result = cancel ? "409 要求已取消，未送出" : "401 登入已失效，未送出";
        Assert.Contains(sessions.Recent(), r => r.Role == "Operator" && r.Result == result);
    }

    [Fact]
    public void LogoutRevokesSessionEvenWhenAuditFails()
    {
        var sessions = new Sessions(folder);
        var context = new DefaultHttpContext();
        context.Request.Headers.Authorization = "Bearer " + sessions.Login(Account("Engineer"))!.Token;
        Assert.Equal("Engineer", sessions.Role(context));
        using var db = OpenOperations();
        Run(db, "CREATE TRIGGER broken BEFORE INSERT ON audit BEGIN SELECT RAISE(ABORT,'test'); END");
        Assert.Throws<SqliteException>(() => sessions.Logout(context));
        Run(db, "DROP TRIGGER broken");
        Assert.Null(sessions.Role(context));
        Assert.Equal(401, sessions.Manage(context, "Operator", reset: true).Status);
    }

    [Fact]
    public async Task AlarmActionAlwaysLeavesOperatorRecord()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0));
        builder.Services.AddOperations(folder);
        var alarms = new AlarmEngine(folder);
        builder.Services.AddSingleton(alarms);
        await using var app = builder.Build();
        // 記錄伺服器何時收到確認、何時發現用戶端放棄、何時處理完。
        TaskCompletionSource received = new(), abandoned = new(), finished = new();
        app.Use(async (context, next) =>
        {
            if (context.Request.Path != "/api/alarms/ack") { await next(); return; }
            using var _ = context.RequestAborted.Register(() => abandoned.TrySetResult());
            received.TrySetResult();
            try { await next(); } finally { finished.TrySetResult(); }
        });
        app.MapAlarms();
        await app.StartAsync();
        var sessions = app.Services.GetRequiredService<Sessions>();
        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        client.DefaultRequestHeaders.Authorization = new("Bearer", sessions.Login(Account("Supervisor"))!.Token);
        // 尚未判斷過警報時，不能回傳空清單讓人以為沒有警報。
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.GetAsync("/api/alarms")).StatusCode);
        alarms.Update(new(DateTimeOffset.UtcNow, [new("XS-101", 1, 1, "", Quality.Good, 0, 1)]));
        var id = Assert.Single(alarms.List()).Id;
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/api/alarms")).StatusCode);
        using var db = OpenOperations();
        // 畫面等不到回應而放棄後，這次確認不得在稍後生效。
        Run(db, "BEGIN IMMEDIATE");
        var limit = TimeSpan.FromSeconds(10);
        using (var giveUp = new CancellationTokenSource())
        {
            var post = client.PostAsJsonAsync("/api/alarms/ack", new AlarmRequest(id), giveUp.Token);
            await received.Task.WaitAsync(limit);
            await Task.Delay(300); // 讓伺服器進入等待稽核的階段
            giveUp.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => post);
        }
        await abandoned.Task.WaitAsync(limit);
        Run(db, "ROLLBACK");
        await finished.Task.WaitAsync(limit);
        Assert.Equal("未確認", Assert.Single(alarms.List()).State);
        // 稽核完全寫不進去：警報狀態不得改變。
        Run(db, "CREATE TRIGGER broken BEFORE INSERT ON audit BEGIN SELECT RAISE(ABORT,'test'); END");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.PostAsJsonAsync("/api/alarms/ack", new AlarmRequest(id))).StatusCode);
        Assert.Equal("未確認", Assert.Single(alarms.List()).State);
        // 只有事後的結果寫不進去：仍查得到是誰操作。
        Run(db, "DROP TRIGGER broken; CREATE TRIGGER broken BEFORE INSERT ON audit WHEN NEW.result='成功' BEGIN SELECT RAISE(ABORT,'test'); END");
        await client.PostAsJsonAsync("/api/alarms/ack", new AlarmRequest(id));
        Assert.Contains(sessions.Recent(), r => r.Username == "Supervisor" && r.Action.Contains(id));
    }

    [Fact]
    public void AnonymousRequestsCannotHideOrBloatAudit()
    {
        var sessions = new Sessions(folder);
        Assert.NotNull(sessions.Login(Account("Engineer")));
        using (var db = OpenOperations()) // 直接寫入大量拒絕紀錄，比逐筆呼叫快
            Run(db, """
                WITH RECURSIVE n(i) AS (VALUES(1) UNION ALL SELECT i+1 FROM n WHERE i<300)
                INSERT INTO audit(utc,username,role,action,result) SELECT i,'','','查閱稽核','拒絕' FROM n;
                WITH RECURSIVE n(i) AS (VALUES(1) UNION ALL SELECT i+1 FROM n WHERE i<300)
                INSERT INTO audit(utc,username,role,action,result) SELECT i,'Operator','Operator','登入','鎖定' FROM n;
                """);
        Assert.Null(sessions.Login(new(new string('x', 100_000) + "\n200 成功", "x")));
        var rows = sessions.Recent();
        Assert.Contains(rows, r => r is { Username: "Engineer", Result: "成功" });
        Assert.Equal(51, rows.Length);
        Assert.Equal(200, rows[0].Username.Length);
        sessions.Log(new DefaultHttpContext(), "第一行\r\n第二行", "拒絕");
        Assert.Equal("第一行  第二行", sessions.Recent()[0].Action);
    }

    [Theory]
    [InlineData("GET", "Origin", "https://evil.example", "", 403)]
    [InlineData("POST", "Origin", "null", "", 403)]
    [InlineData("GET", "Sec-Fetch-Site", "cross-site", "no-cors", 403)]
    [InlineData("GET", "Sec-Fetch-Site", "cross-site", "navigate", 200)] // 點連結開啟
    [InlineData("GET", "Sec-Fetch-Site", "none", "navigate", 200)]       // 直接輸入網址
    [InlineData("POST", "X-None", "1", "", 200)]                         // 中控畫面不送瀏覽器標頭
    public async Task RequestsFromOtherWebSitesAreRejected(string method, string header, string value, string mode, int expected)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0));
        await using var app = builder.Build();
        app.UseBrowserGuard();
        app.Map("/probe", () => "ok");
        await app.StartAsync();
        using var client = new HttpClient();
        using var request = new HttpRequestMessage(new(method), app.Urls.Single() + "/probe");
        request.Headers.Add(header, value);
        if (mode != "") request.Headers.Add("Sec-Fetch-Mode", mode);
        Assert.Equal(expected, (int)(await client.SendAsync(request)).StatusCode);
    }

    [Fact]
    public void NewDatabaseKeepsOldPasswordFileAside()
    {
        _ = new Sessions(folder);
        var old = Account("Engineer");
        File.Delete(Path.Combine(folder, "operations.db"));
        var sessions = new Sessions(folder);
        Assert.NotNull(sessions.Login(Account("Engineer")));
        Assert.Null(sessions.Login(old));
        Assert.Contains(old.Password, File.ReadAllText(Assert.Single(Directory.GetFiles(folder, "accounts-old-*.txt"))));
    }

    [Fact]
    [SupportedOSPlatform("windows")]
    public void PasswordFilesAreReadableOnlyByCurrentUserAndSystem()
    {
        if (!OperatingSystem.IsWindows()) return; // ACL（檔案存取清單）是 Windows 的權限機制
        var current = Path.Combine(folder, "accounts.txt");
        File.WriteAllText(current, "舊版留下、權限沿用資料夾的密碼檔");
        _ = new Sessions(folder);
        using var identity = WindowsIdentity.GetCurrent();
        var expected = new[]
        {
            identity.User!.Value,
            new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null).Value,
            new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null).Value
        };
        foreach (var file in new[] { current, Assert.Single(Directory.GetFiles(folder, "accounts-old-*.txt")) })
        {
            var security = new FileInfo(file).GetAccessControl();
            Assert.True(security.AreAccessRulesProtected); // 不繼承資料夾權限
            var rules = security.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>().ToArray();
            Assert.Equal(expected.Order(), rules.Select(r => r.IdentityReference.Value).Order());
            Assert.All(rules, r => Assert.Equal(AccessControlType.Allow, r.AccessControlType));
        }
        Assert.Equal(4, File.ReadLines(current).Count()); // 目前使用者仍讀得到
    }

    [Fact]
    public async Task ReadbackMustAgreeWithRequest()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var commands = new CommandService(((IPEndPoint)listener.LocalEndpoint).Port, timeoutMs: 5000);
        var alarms = new AlarmEngine(folder);
        var sessions = new Sessions(folder);
        var context = new DefaultHttpContext();
        context.Request.Headers.Authorization = "Bearer " + sessions.Login(Account("Operator"))!.Token;
        var state = new LiveState();
        foreach (bool match in new[] { true, false })
        {
            state.Latest = new(DateTimeOffset.UtcNow, [new("LIC-101.SP", 1, 0, "mm", Quality.Good, -50, 50)]);
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            var task = Waiting.OnThread(() => commands.Execute(context, new("LIC-101.SP", -12.5), sessions, state, alarms));
            using var client = await listener.AcceptTcpClientAsync(stop.Token);
            using var stream = client.GetStream();
            var write = new byte[19];
            await stream.ReadExactlyAsync(write, stop.Token);
            Assert.Equal(new byte[] {1,16,0,100,0,3,6}, write[6..13]);
            Assert.Equal(new byte[] {0,20,255,131}, write[15..]);
            write[5] = 6;
            await stream.WriteAsync(write[..12], stop.Token);
            byte[] read = new byte[12];
            await stream.ReadExactlyAsync(read, stop.Token);
            read[5] = 9;
            byte[] result = [..read[..8],6,write[13],write[14],0,0,0,0];
            await stream.WriteAsync(result, stop.Token);
            await stream.ReadExactlyAsync(read, stop.Token);
            Assert.Equal(new byte[] {1,4,0,20,0,1}, read[6..]);
            read[5] = 5;
            byte[] response = [..read[..8],2,255,(byte)(match ? 131 : 130)];
            await stream.WriteAsync(response, stop.Token);
            var (status, reply) = await task;
            Assert.Equal(match ? 200 : 409, status);
            Assert.Equal(match, reply.Accepted);
        }
    }
}
