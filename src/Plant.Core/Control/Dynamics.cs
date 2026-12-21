namespace Plant.Core;

public static class Dynamics
{
    public const double Dt = 1.0 / SimulationClock.StepsPerSecond;

    // 一階延遲：每一步只走完剩餘差距的一部分。
    public static double Lag(double current, double target, double seconds)
    {
        if (!double.IsFinite(seconds) || seconds <= 0)
            throw new ArgumentOutOfRangeException(nameof(seconds));
        return current + (target - current) * (1 - Math.Exp(-Dt / seconds));
    }
}

public sealed class PiController(double kp, double ki, double min, double max)
{
    public double Integral { get; private set; }

    public double Update(double error, double feedForward = 0)
    {
        if (!double.IsFinite(error) || !double.IsFinite(feedForward))
            throw new ArgumentException("控制輸入必須為有限值。");
        double output = feedForward + kp * error + Integral;
        double change = ki * error * Dynamics.Dt;
        // 已達上限時只允許往下調，反之亦然。
        if ((change > 0 && output < max) || (change < 0 && output > min))
            Integral += change > 0 ? Math.Min(change, max - output) : Math.Max(change, min - output);
        return Math.Clamp(output, min, max);
    }
}

