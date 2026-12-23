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
            Pooling = false
        }.ToString();
        using var db = Open();
        using var transaction = db.BeginTransaction();
        using var command = db.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS accounts(
                name TEXT PRIMARY KEY COLLATE NOCASE, hash TEXT NOT NULL,
                failures INTEGER DEFAULT 0, lockedUntil INTEGER DEFAULT 0);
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

    internal LoginResult? Login(LoginRequest request)
    {
        lock (gate)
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
                Append(username, role, "登入", role == "" ? "拒絕" : "鎖定");
                return null;
            }
            bool ok = request.Password is { Length: > 0 and <= 256 }
                && hasher.VerifyHashedPassword(role, hash, request.Password) != PasswordVerificationResult.Failed;
            failures = ok ? 0 : failures + 1;
            bool locked = failures >= 5;
            command.CommandText = "UPDATE accounts SET failures=$failures, lockedUntil=$until WHERE name=$user";
            command.Parameters.AddWithValue("$failures", locked ? 0 : failures);
            command.Parameters.AddWithValue("$until", locked ? now.AddMinutes(15).UtcTicks : 0);
            command.ExecuteNonQuery();
            Append(role, role, "登入", ok ? "成功" : locked ? "鎖定" : "拒絕");
            if (!ok) return null;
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
            finally { tickets.Remove(Token(context)); }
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

            using var db = Open();
            using var transaction = db.BeginTransaction();
            using var command = db.CreateCommand();
            command.Transaction = transaction;
            string? password = reset ? Convert.ToHexString(RandomNumberGenerator.GetBytes(16)) : null;
            command.CommandText = """
                UPDATE accounts SET failures=0, lockedUntil=0, hash=COALESCE($hash, hash)
                WHERE name=$name
                """;
            command.Parameters.AddWithValue("$name", username);
            command.Parameters.AddWithValue("$hash", password == null
                ? DBNull.Value : hasher.HashPassword(username, password));
            if (command.ExecuteNonQuery() != 1) throw new InvalidOperationException("帳號資料不完整");
            // 帳號變更與稽核一起提交，不把密碼存入稽核或初始密碼檔。
            WriteAudit(db, transaction, role, role, action, "200 成功", null, null, null);
            transaction.Commit();
            foreach (var token in tickets.Keys.Where(key => tickets[key].Role == username).ToArray())
                tickets.Remove(token);
            return (200, password);
        }
    }

    internal void Log(HttpContext context, string action, string result, string? tag, double? oldValue, double? newValue)
    {
        LogAs(Role(context), action, result, tag, oldValue, newValue);
    }

    // 指令執行到一半可能登出，由呼叫端傳入開始時的角色，紀錄才找得到操作者。
    internal void LogAs(string? role, string action, string result, string? tag, double? oldValue, double? newValue)
        => Append(role ?? "", role ?? "", action, result, tag, oldValue, newValue);

    void Append(string user, string role, string action, string result,
        string? tag = null, double? oldValue = null, double? newValue = null)
    {
        using var db = Open();
        WriteAudit(db, null, user, role, action, result, tag, oldValue, newValue);
    }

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
        command.Parameters.AddWithValue("$user", user);
        command.Parameters.AddWithValue("$role", role);
        command.Parameters.AddWithValue("$action", action);
        command.Parameters.AddWithValue("$result", result);
        command.Parameters.AddWithValue("$tag", (object?)tag ?? DBNull.Value);
        command.Parameters.AddWithValue("$old", (object?)oldValue ?? DBNull.Value);
        command.Parameters.AddWithValue("$new", (object?)newValue ?? DBNull.Value);
        command.ExecuteNonQuery();
    }

    internal AuditItem[] Recent()
    {
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = "SELECT utc,username,role,action,result FROM audit ORDER BY id DESC LIMIT 200";
        using var reader = command.ExecuteReader();
        var items = new List<AuditItem>();
        while (reader.Read())
            items.Add(new(new DateTimeOffset(reader.GetInt64(0), TimeSpan.Zero), reader.GetString(1),
                reader.GetString(2), reader.GetString(3), reader.GetString(4)));
        return items.ToArray();
    }
}
