namespace Shared;

public record LimitSetting(string Key, string Message, decimal Value, decimal DefaultValue, decimal Min, decimal Max, string Unit);
public record LimitRequest(string Key, decimal? Value);
