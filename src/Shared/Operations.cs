namespace Shared;

public record AlarmItem(string Id,string Tag,string Message,string Priority,string Action,string State,DateTimeOffset RaisedAt,DateTimeOffset? ShelvedUntil);
public record LoginRequest(string Username,string Password);
public record LoginResult(string Token,string Role);
// Value 可為 null，才能分辨「漏填」與「明確要求 0」（例如停泵）。
public record CommandRequest(string Tag,double? Value);
public record CommandResult(string Message,bool Accepted);
public record AuditItem(DateTimeOffset Timestamp,string Username,string Role,string Action,string Result);
public record AlarmRequest(string Id,int Minutes = 0);
