namespace Shared;

// 無有效區間時，電量與累計值均不顯示為零。
public record EnergyPeriod(string Period, double? KWh, double? CumulativeKWh,
    double CoveredSeconds, double PeriodSeconds);
