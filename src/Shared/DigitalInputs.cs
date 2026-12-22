namespace Shared;

public record DiSetting(int Station, string Tag, string Name, bool Enabled);
public record DiSelection(int Station, string[] Tags);
public record DiEvent(DateTimeOffset Timestamp, int Station, string Tag, string Name, bool Active, bool Alarm);
