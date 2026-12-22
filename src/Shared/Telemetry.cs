namespace Shared;

public enum Quality { Good, Bad, OutOfRange }

public record Reading(string Tag, int Station, double? Value, string Unit, Quality Quality, double Min, double Max);
public record Snapshot(DateTimeOffset Timestamp, Reading[] Readings)
{
    public Dictionary<string, decimal> Limits { get; init; } = new();
}
public record HistoryPoint(DateTimeOffset Timestamp, double? Value, Quality Quality);
