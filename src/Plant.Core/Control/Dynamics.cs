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

public sealed class PiController
{
    readonly double kp, ki, min, max;
    public double Integral { get; private set; }

    // 增益與上下限寫錯時，在建立時就報錯，而不是運轉中才出錯。
    public PiController(double kp, double ki, double min, double max)
    {
        if (!double.IsFinite(kp) || !double.IsFinite(ki) || !double.IsFinite(min) || !double.IsFinite(max))
            throw new ArgumentException("PI 參數必須為有限值。");
        if (min > max)
            throw new ArgumentException("PI 輸出下限不可大於上限。");
        (this.kp, this.ki, this.min, this.max) = (kp, ki, min, max);
    }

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

