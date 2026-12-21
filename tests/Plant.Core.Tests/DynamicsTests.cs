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
        Assert.Equal(sign, new PiController(2, 1, -1, 1).Update(sign), 8);
    }
}
