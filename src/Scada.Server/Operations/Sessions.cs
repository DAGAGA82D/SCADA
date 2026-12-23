using System.Security.Cryptography;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.Sqlite;
using Shared;

namespace Scada.Server.Operations;

public sealed partial class Sessions
{
    readonly string connectionString;
    readonly PasswordHasher<string> hasher = new();
    readonly TimeProvider clock;
    readonly object gate = new();
    readonly Dictionary<string, (string Role, DateTimeOffset Expires)> tickets = new();
    static readonly string[] Names = ["Observer", "Operator", "Supervisor", "Engineer"];

    public Sessions(string folder, TimeProvider? timeProvider = null)
    {
        clock = timeProvider ?? TimeProvider.System;
        Directory.CreateDirectory(folder);
        connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = Path.Combine(folder, "operations.db"),
            Pooling = false, DefaultTimeout = 5 // 資料庫被鎖住時，最多等 5 秒就回報失敗
        }.ToString();
        using var db = Open();
        using var transaction = db.BeginTransaction();
        using var command = db.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS accounts(
                name TEXT PRIMARY KEY COLLATE NOCASE, hash TEXT NOT NULL,
                failures INTEGER DEFAULT 0, lockedUntil INTEGER DEFAULT 0);
            CREATE TABLE IF NOT EXISTS recovery(
                id INTEGER PRIMARY KEY CHECK(id=1), hash TEXT NOT NULL,
                failures INTEGER NOT NULL DEFAULT 0, lockedUntil INTEGER NOT NULL DEFAULT 0);
            CREATE TABLE IF NOT EXISTS audit(
                id INTEGER PRIMARY KEY, utc INTEGER NOT NULL, username TEXT, role TEXT,
                action TEXT, result TEXT, tag TEXT, oldValue REAL, newValue REAL);
            CREATE TRIGGER IF NOT EXISTS preventUpdate BEFORE UPDATE ON audit
                BEGIN SELECT RAISE(ABORT, 'append only'); END;
            CREATE TRIGGER IF NOT EXISTS preventDelete BEFORE DELETE ON audit
                BEGIN SELECT RAISE(ABORT, 'append only'); END;
            SELECT COUNT(*) FROM accounts;
            """;
        if ((long)command.ExecuteScalar()! == 0)
        {
            // 僅首次初始化產生交付檔。移走密碼檔後不會在下次啟動重新產生。
            // 資料庫是新的，舊密碼檔就已無效。改名保留，不覆寫也不讓伺服器無法啟動。
            var accountsFile = Path.Combine(folder, "accounts.txt");
            if (File.Exists(accountsFile))
            {
                PrivateFile.Restrict(accountsFile); // 舊版產生的檔案可能還沿用資料夾權限
                File.Move(accountsFile, Path.Combine(folder, $"accounts-old-{clock.GetUtcNow():yyyyMMddHHmmssfff}.txt"));
            }
            using var file = new StreamWriter(PrivateFile.Create(accountsFile));
            foreach (var name in Names)
            {
                var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
                command.CommandText = "INSERT INTO accounts(name,hash) VALUES($name,$hash)";
                command.Parameters.Clear();
                command.Parameters.AddWithValue("$name", name);
                command.Parameters.AddWithValue("$hash", hasher.HashPassword(name, password));
                command.ExecuteNonQuery();
                file.WriteLine($"{name}\t{password}");
            }
        }
        transaction.Commit();
        LoadDiSettings(db);
    }

    SqliteConnection Open()
    {
        var db = new SqliteConnection(connectionString);
        db.Open();
        return db;
    }

    // 由持有 gate 的呼叫端共用登入與重新驗證的鎖定規則。
    string Verify(LoginRequest request, string action)
    {
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = "SELECT name,hash,failures,lockedUntil FROM accounts WHERE name=$user";
        var username = request.Username ?? "";
        command.Parameters.AddWithValue("$user", username);
        string role = "", hash = "";
        int failures = 0;
        long lockedUntil = 0;
        using (var reader = command.ExecuteReader())
        {
            if (reader.Read())
            {
                role = reader.GetString(0);
                hash = reader.GetString(1);
                failures = reader.GetInt32(2);
                lockedUntil = reader.GetInt64(3);
            }
        }

        var now = clock.GetUtcNow();
        if (role == "" || lockedUntil > now.UtcTicks)
        {
            Append(username, role, action, role == "" ? "拒絕" : "鎖定");
            return "";
        }
        bool ok = request.Password is { Length: > 0 and <= 256 }
            && hasher.VerifyHashedPassword(role, hash, request.Password) != PasswordVerificationResult.Failed;
        // 第 5 次錯誤起依序等待 1、2、4、8 秒。等待中的要求已在上方返回，不會延長期限。
        failures = ok ? 0 : Math.Min(failures + 1, 8);
        int waitSeconds = failures switch { 5 => 1, 6 => 2, 7 => 4, 8 => 8, _ => 0 };
        command.CommandText = "UPDATE accounts SET failures=$failures, lockedUntil=$until WHERE name=$user";
        command.Parameters.AddWithValue("$failures", failures);
        command.Parameters.AddWithValue("$until", waitSeconds > 0 ? now.AddSeconds(waitSeconds).UtcTicks : 0);
        command.ExecuteNonQuery();
        Append(role, role, action, ok ? "成功" : waitSeconds > 0 ? "鎖定" : "拒絕");
        return ok ? role : "";
    }

    internal LoginResult? Login(LoginRequest request)
    {
        lock (gate)
        {
            var role = Verify(request, "登入");
            if (role == "") return null;
            var now = clock.GetUtcNow();
            foreach (var token in tickets.Keys.Where(key => tickets[key].Expires <= now).ToArray())
                tickets.Remove(token);
            var id = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
            tickets[id] = (role, now.AddHours(8));
            return new LoginResult(id, role);
        }
    }

    static string Token(HttpContext context)
    {
        string auth = context.Request.Headers.Authorization.ToString();
        return auth.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? auth[7..] : "";
    }

    public string? Role(HttpContext context)
    {
        lock (gate)
        {
            return tickets.TryGetValue(Token(context), out var ticket) && ticket.Expires > clock.GetUtcNow()
                ? ticket.Role : null;
        }
    }

    internal void Logout(HttpContext context)
    {
        lock (gate)
        {
            // 就算稽核寫入失敗，也一定要撤銷登入。
            try { Log(context, "登出", "成功"); }
            finally
            {
                tickets.Remove(Token(context));
                if (pending?.Token == Token(context)) pending = null;
                if (recovery?.Token == Token(context)) recovery = null;
            }
        }
    }

    public void Log(HttpContext context, string action, string result)
        => Log(context, action, result, null, null, null);

    internal (int Status, string? Password) Manage(HttpContext context, string username, bool reset)
    {
        lock (gate)
        {
            var role = Role(context);
            string action = (reset ? "重設密碼並解鎖 " : "解除鎖定 ") + username;
            if (role != "Engineer" || !Names.Contains(username))
            {
                int status = role == null ? 401 : role != "Engineer" ? 403 : 400;
                Log(context, action, $"{status} 拒絕");
                return (status, null);
            }

            if (reset && username == "Engineer")
            {
                Log(context, action, "403 必須分兩步變更");
                return (403, null);
            }
            string? password = reset ? Convert.ToHexString(RandomNumberGenerator.GetBytes(16)) : null;
            UpdateAccount(role, username, action, password == null ? null : hasher.HashPassword(username, password));
            return (200, password);
        }
    }

    sealed record PendingChange(string Token, string Hash, DateTimeOffset Expires);
    PendingChange? pending;

    internal (int Status, string? Password) ChangePassword(HttpContext context, string step, string? input)
    {
        lock (gate)
        {
            var role = Role(context);
            string action = "變更工程師密碼 " + step;
            if (role != "Engineer")
            {
                Log(context, action, "拒絕");
                return (role == null ? 401 : 403, null);
            }

            var token = Token(context);
            if (step == "prepare")
            {
                if (Verify(new LoginRequest(role, input ?? ""), action) == "") return (400, null);
                var password = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
                pending = new(token, hasher.HashPassword(role, password), clock.GetUtcNow().AddMinutes(5));
                return (200, password);
            }

            if (pending?.Expires <= clock.GetUtcNow()) pending = null;
            if (pending == null || pending.Token != token)
            {
                Log(context, action, "無有效申請");
                return (409, null);
            }
            if (step == "cancel")
            {
                pending = null;
                Log(context, action, "已取消");
                return (204, null);
            }
            if (step != "confirm" || input?.Length != 32 ||
                hasher.VerifyHashedPassword(role, pending.Hash, input) == PasswordVerificationResult.Failed)
            {
                Log(context, action, "拒絕");
                return (400, null);
            }
            // 確認與撤銷登入都在同一把鎖內，第二次確認不能重複生效。
            UpdateAccount(role, role, action, pending.Hash);
            return (204, null);
        }
    }

    void UpdateAccount(string role, string username, string action, string? hash)
    {
        using var db = Open();
        using var transaction = db.BeginTransaction();
        using var command = db.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            UPDATE accounts SET failures=0, lockedUntil=0, hash=COALESCE($hash, hash)
            WHERE name=$name
            """;
        command.Parameters.AddWithValue("$name", username);
        command.Parameters.AddWithValue("$hash", (object?)hash ?? DBNull.Value);
        if (command.ExecuteNonQuery() != 1) throw new InvalidOperationException("帳號資料不完整");
        // 帳號變更與稽核一起提交，不把密碼存入稽核或初始密碼檔。
        WriteAudit(db, transaction, role, role, action, "200 成功", null, null, null);
        transaction.Commit();
        RevokeSessions(username);
    }

    void RevokeSessions(string username)
    {
        foreach (var token in tickets.Keys.Where(key => tickets[key].Role == username).ToArray())
            tickets.Remove(token);
        if (username == "Engineer")
        {
            pending = null;
            recovery = null;
        }
    }

    internal void Log(HttpContext context, string action, string result, string? tag, double? oldValue, double? newValue)
    {
        LogAs(Role(context), action, result, tag, oldValue, newValue);
    }

    // 指令執行到一半可能登出，由呼叫端傳入開始時的角色，紀錄才找得到操作者。
    internal void LogAs(string? role, string action, string result,
        string? tag = null, double? oldValue = null, double? newValue = null)
        => Append(role ?? "", role ?? "", action, result, tag, oldValue, newValue);

    void Append(string user, string role, string action, string result,
        string? tag = null, double? oldValue = null, double? newValue = null)
    {
        using var db = Open();
        WriteAudit(db, null, user, role, action, result, tag, oldValue, newValue);
    }

    // 用戶端傳來的文字可能很長或含換行。截短並換成空白，避免塞滿磁碟或混淆稽核畫面。
    static string Clean(string text) =>
        new(text.Take(200).Select(c => char.IsControl(c) ? ' ' : c).ToArray());

    void WriteAudit(SqliteConnection db, SqliteTransaction? transaction, string user,
        string role, string action, string result, string? tag, double? oldValue, double? newValue)
    {
        using var command = db.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO audit(utc,username,role,action,result,tag,oldValue,newValue)
            VALUES($time,$user,$role,$action,$result,$tag,$old,$new)
            """;
        command.Parameters.AddWithValue("$time", clock.GetUtcNow().UtcTicks);
        command.Parameters.AddWithValue("$user", Clean(user));
        command.Parameters.AddWithValue("$role", role);
        command.Parameters.AddWithValue("$action", Clean(action));
        command.Parameters.AddWithValue("$result", result);
        command.Parameters.AddWithValue("$tag", (object?)(tag == null ? null : Clean(tag)) ?? DBNull.Value);
        command.Parameters.AddWithValue("$old", (object?)oldValue ?? DBNull.Value);
        command.Parameters.AddWithValue("$new", (object?)newValue ?? DBNull.Value);
        command.ExecuteNonQuery();
    }

    internal AuditItem[] Recent()
    {
        using var db = Open();
        using var command = db.CreateCommand();
        // 登入失敗或未登入的要求任何人都能大量產生，另外限量，才不會把真正的操作擠出畫面。
        command.CommandText = """
            SELECT utc,username,role,action,result FROM audit WHERE id IN (
                SELECT id FROM (SELECT id FROM audit
                    WHERE role<>'' AND NOT (action='登入' AND result<>'成功') ORDER BY id DESC LIMIT 200)
                UNION ALL
                SELECT id FROM (SELECT id FROM audit
                    WHERE role='' OR (action='登入' AND result<>'成功') ORDER BY id DESC LIMIT 50))
            ORDER BY id DESC
            """;
        using var reader = command.ExecuteReader();
        var items = new List<AuditItem>();
        while (reader.Read())
            items.Add(new(new DateTimeOffset(reader.GetInt64(0), TimeSpan.Zero), reader.GetString(1),
                reader.GetString(2), reader.GetString(3), reader.GetString(4)));
        return items.ToArray();
    }
}
