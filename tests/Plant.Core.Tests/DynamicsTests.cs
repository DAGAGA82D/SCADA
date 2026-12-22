namespace Plant.Core.Tests;

public class DynamicsTests
{
    [Fact]
    public void LagReachesOneTimeConstant()
    {
        double y = 0;
        for (int i = 0; i < 10; i++) y = Dynamics.Lag(y, 1, 1);
        Assert.Equal(1 - Math.Exp(-1), y, 10);
        Assert.Throws<ArgumentOutOfRangeException>(() => Dynamics.Lag(1, 2, 0));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(-1)]
    public void IntegralStopsAtLimitAndRecovers(int sign)
    {
        var pi = new PiController(0, 1, -1, 1);
        for (int i = 0; i < 100; i++) pi.Update(sign);
        Assert.Equal(sign, pi.Integral, 8);
        Assert.Equal(sign, pi.Update(-sign), 8);
        Assert.Equal(sign * 0.9, pi.Integral, 8);
        // 比例項單獨就超過上限時，積分不能再往外累加，也不能被拉回。
        var saturated = new PiController(2, 1, -1, 1);
        Assert.Equal(sign, saturated.Update(sign), 8);
        Assert.Equal(0, saturated.Integral);
    }

    // 參數錯誤要在建立時就發現，而不是運轉中才出錯。
    [Theory]
    [InlineData(1, 1, 1, -1)]
    [InlineData(double.NaN, 1, -1, 1)]
    [InlineData(1, double.PositiveInfinity, -1, 1)]
    public void RejectsInvalidSettings(double kp, double ki, double min, double max)
    {
        Assert.Throws<ArgumentException>(() => new PiController(kp, ki, min, max));
    }
}
