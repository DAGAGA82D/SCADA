namespace Plant.Core;

public sealed class SimulationClock
{
    // M1 計畫指定每 0.1 秒計算一次。從步數換算，避免反覆加小數造成誤差。
    public const int StepsPerSecond = 10;
    public long Steps { get; private set; }
    public double Seconds => (double)Steps / StepsPerSecond;
    public void Advance() => Steps++;
}
