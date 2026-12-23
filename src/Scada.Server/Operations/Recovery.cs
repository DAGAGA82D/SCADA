using System.Security.Cryptography;
using Microsoft.AspNetCore.Identity;

namespace Scada.Server.Operations;

public record RecoveryInput(string? Id, string? Code, string? Password);

public sealed partial class Sessions
{
    // 換發只綁定原登入。以復原碼申請時沒有登入，另須確認新密碼。
    sealed record PendingRecovery(string Id, string? Token, string CodeHash, string? PasswordHash,
        DateTimeOffset Expires);
    PendingRecovery? recovery;

    internal IResult Recover(HttpContext context, string step, RecoveryInput request)
    {
        lock (gate)
        {
            if (step == "confirm") return ConfirmRecovery(context, request);

            string? token = null;
            string? password = null;
            if (step == "enroll")
            {
                var role = Role(context);
                if (role != "Engineer")
                {
                    Log(context, "換發復原碼", "拒絕");
                    return Results.StatusCode(role == null ? 401 : 403);
                }
                if (Verify(new(role, request.Password ?? ""), "換發復原碼驗證") == "")
                    return Results.BadRequest();
                token = Token(context);
            }
            else
            {
                int status = VerifyRecoveryCode(request.Code);
                if (status != 200) return Results.StatusCode(status);
                password = NewSecret();
            }

            var id = NewSecret();
            var code = NewSecret();
            recovery = new(id, token, hasher.HashPassword("Engineer", code),
                password == null ? null : hasher.HashPassword("Engineer", password),
                clock.GetUtcNow().AddMinutes(5));
            return Results.Json(new { id, code, password });
        }
    }

    static string NewSecret() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16));

    bool Matches(string? value, string hash) =>
        value?.Length == 32 &&
        hasher.VerifyHashedPassword("Engineer", hash, value) != PasswordVerificationResult.Failed;

    int VerifyRecoveryCode(string? code)
    {
        const string action = "驗證工程師復原碼";
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = "SELECT hash, failures, lockedUntil FROM recovery WHERE id=1";
        var now = clock.GetUtcNow();
        string? hash = null;
        int failures = 0;
        long lockedUntil = 0;
        using (var reader = command.ExecuteReader())
        {
            if (reader.Read())
            {
                hash = reader.GetString(0);
                failures = reader.GetInt32(1);
                lockedUntil = reader.GetInt64(2);
            }
        }
        if (hash == null || lockedUntil > now.UtcTicks)
        {
            Append("", "", action, hash == null ? "拒絕" : "暫停");
            return hash == null ? 400 : 429;
        }
        bool valid = Matches(code, hash);
        failures = valid ? 0 : failures + 1;
        bool locked = failures >= 5;
        command.CommandText = "UPDATE recovery SET failures=$failures, lockedUntil=$until WHERE id=1";
        command.Parameters.AddWithValue("$failures", locked ? 0 : failures);
        command.Parameters.AddWithValue("$until", locked ? now.AddMinutes(15).UtcTicks : 0);
        command.ExecuteNonQuery();
        Append("", "", action, valid ? "成功" : locked ? "暫停" : "拒絕");
        return valid ? 200 : locked ? 429 : 400;
    }

    IResult ConfirmRecovery(HttpContext context, RecoveryInput input)
    {
        const string action = "確認工程師復原申請";
        if (recovery?.Expires <= clock.GetUtcNow()) recovery = null;
        var change = recovery;
        if (change == null || change.Id != input.Id)
        {
            Log(context, action, "無有效申請");
            return Results.Conflict();
        }
        if (change.Token != null && (Role(context) != "Engineer" || change.Token != Token(context)))
        {
            Log(context, action, "拒絕");
            return Results.StatusCode(Role(context) == null ? 401 : 403);
        }
        if (!Matches(input.Code, change.CodeHash) ||
            (change.PasswordHash != null && !Matches(input.Password, change.PasswordHash)))
        {
            Log(context, action, "確認不符");
            return Results.BadRequest();
        }

        // 舊復原碼必須在新密碼與稽核都能寫入後才失效。
        using var db = Open();
        using var transaction = db.BeginTransaction();
        using var command = db.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO recovery(id, hash) VALUES(1, $code)
            ON CONFLICT(id) DO UPDATE SET hash=$code, failures=0, lockedUntil=0
            """;
        command.Parameters.AddWithValue("$code", change.CodeHash);
        command.ExecuteNonQuery();
        if (change.PasswordHash != null)
        {
            command.CommandText = """
                UPDATE accounts SET hash=$password, failures=0, lockedUntil=0 WHERE name='Engineer'
                """;
            command.Parameters.AddWithValue("$password", change.PasswordHash);
            if (command.ExecuteNonQuery() != 1) throw new InvalidOperationException("工程師帳號不存在");
        }
        WriteAudit(db, transaction, "Engineer", "Engineer",
            change.PasswordHash == null ? "換發復原碼" : "使用復原碼重設密碼", "成功", null, null, null);
        transaction.Commit();
        recovery = null;
        if (change.PasswordHash != null) RevokeSessions("Engineer");
        return Results.NoContent();
    }
}
