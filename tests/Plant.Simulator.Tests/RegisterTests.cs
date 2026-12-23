using Plant.Core;

// 直接呼叫 Registers.Handle，不經網路，檢查暫存器內容與點位表一致。
public class RegisterTests
{
    // FC04 請求：功能碼、起始位址、數量，位址與數量皆為 16 位元大端序。
    static short[] ReadWords(Registers map, int station, int start, int count)
    {
        byte[] reply = map.Handle(station, [4, 0, (byte)start, 0, (byte)count]);
        Assert.Equal(4, reply[0]);
        return Enumerable.Range(0, count)
            .Select(i => (short)(reply[2 + i * 2] << 8 | reply[3 + i * 2])).ToArray();
    }

    static byte ReadBits(Registers map, int station, int count) =>
        map.Handle(station, [2, 0, 0, 0, (byte)count])[2];

    // 期望值 = 點位表的滿載值 × 倍率。程式的倍率或順序寫錯就會失敗。
    [Fact]
    public void FullLoadMatchesTagTable()
    {
        var map = new Registers();
        Assert.Equal(new short[] { 0, 1100, 1000, 5400, 3600, 3600, -50, 250, 28000, 2000, 0, 0, 0 },
            ReadWords(map, 1, 0, 13));
        // 轉速 36000 是 uint16，超過 short 上限 32767；以 short 讀出時會變成 36000 − 65536。
        Assert.Equal(new short[] { 36000 - 65536, 600, 120, 45, 750, 820 }, ReadWords(map, 2, 0, 6));
        Assert.Equal(new short[] { 1000, 200, 1380, 4270, 6000, 950 }, ReadWords(map, 3, 0, 6));
        Assert.Equal(new short[] { 0, 1000, 5400, 250 }, ReadWords(map, 1, 20, 4));
        Assert.Equal(new short[] { 1000 }, ReadWords(map, 3, 20, 1));
    }

    // 離散輸入依點位表順序，第 0 個點在最低位元。
    [Fact]
    public void FullLoadStatusBits()
    {
        var map = new Registers();
        Assert.Equal(0b011110, ReadBits(map, 1, 6)); // 火焰、送風機、引風機、泵 A
        Assert.Equal(0b010, ReadBits(map, 2, 3));    // 主潤滑油泵
        Assert.Equal(0b01, ReadBits(map, 3, 2));     // 斷路器合閘
    }

    // FC16 命令：一次寫入序號、指令碼、參數，回傳結果碼。
    static short Send(Registers map, int station, byte code, byte parameter)
    {
        map.Handle(station, [16, 0, 100, 0, 3, 6, 0, 1, 0, code, 0, parameter]);
        return ReadWords(map, station, 101, 1)[0];
    }

    [Fact]
    public void BreakerContactOpensBeforePlcDetectsRejection()
    {
        var map = new Registers();
        Assert.Equal(0, Send(map, 1, 97, 7));
        Assert.Equal(0, ReadBits(map, 3, 1));
        Assert.Equal(0, ReadWords(map, 1, 110, 1)[0]);
        map.Advance();
        Assert.Equal((short)Trip.Breaker, ReadWords(map, 1, 110, 1)[0]);
        Assert.Equal(0, ReadBits(map, 3, 1));
    }

    [Fact]
    public void VacuumAlarmMatchesFirstScanAtTwelveKPa()
    {
        var map = new Registers();
        Assert.Equal(0, Send(map, 1, 97, 6));
        for (int i = 0; i < 59; i++) map.Advance();
        Assert.Equal(1190, ReadWords(map, 2, 1, 1)[0]);
        Assert.Equal(0, ReadWords(map, 1, 112, 1)[0]);
        map.Advance();
        Assert.Equal(1200, ReadWords(map, 2, 1, 1)[0]);
        Assert.Equal(1, ReadWords(map, 1, 112, 1)[0]);
    }

    [Theory]
    [InlineData(1, 90)]
    [InlineData(2, 90)]
    [InlineData(3, 90)]
    [InlineData(1, 99)]
    public void TripAndResetRequireZeroParameter(int station, byte code)
    {
        var map = new Registers();
        Assert.Equal(0, Send(map, 1, 98, 5));
        Assert.Equal(1, Send(map, station, code, 1));
        Assert.Equal(1, ReadWords(map, station, 102, 1)[0]);
        Assert.Equal(0, ReadWords(map, 1, 110, 1)[0]);
        Assert.Equal(5, ReadWords(map, 1, 113, 1)[0]);
    }

    // 情境 6 讓冷凝器壓力每模擬秒上升 1 kPa，也就是每步 0.1 kPa，暫存器值（× 100）每步加 10。
    // 只呼叫一次 Advance，由壓力變化推算它實際走了幾步，不由測試自己重複呼叫。
    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    [InlineData(10)]
    public void SpeedCommandRunsMoreStepsPerAdvance(byte speed)
    {
        var map = new Registers();
        Assert.Equal(0, Send(map, 1, 98, speed));
        Assert.Equal(0, Send(map, 1, 97, 6));
        Assert.Equal(600, ReadWords(map, 2, 1, 1)[0]);
        map.Advance();
        Assert.Equal(600 + 10 * speed, ReadWords(map, 2, 1, 1)[0]);
    }

    // 倍速是教官功能，跳機後仍要能切換，才能放慢觀察降速過程。
    [Fact]
    public void SpeedChangeAllowedAfterTrip()
    {
        var scenario = new Scenario();
        Assert.Equal(0, scenario.Execute(1, 98, 10));
        Assert.Equal(0, scenario.Execute(1, 90, 0));
        Assert.Equal(0, scenario.Execute(1, 98, 1));
        Assert.Equal(1, scenario.Speed);
        Assert.Equal(1, scenario.Execute(1, 98, 2));
    }

    // 命令參數是暫存器原始值，依點位表倍率換算。上下限接受，超出 1 個原始單位回傳 1。
    [Theory]
    [InlineData(1, 20, -500, 500)]  // 水位 × 10
    [InlineData(1, 21, 800, 1020)]  // 汽壓 × 100
    [InlineData(1, 22, 5200, 5420)] // 汽溫 × 10
    [InlineData(1, 23, 150, 500)]   // 含氧 × 100
    [InlineData(3, 20, 300, 1000)]  // 負載 × 10
    public void SetpointCommandScaling(int station, int code, short min, short max)
    {
        var map = new Registers();
        var scenario = new Scenario();
        Assert.Equal(1, scenario.Execute(station, code, (short)(min - 1)));
        Assert.Equal(1, scenario.Execute(station, code, (short)(max + 1)));
        Assert.Equal(0, scenario.Execute(station, code, min));
        Assert.Equal(0, scenario.Execute(station, code, max));
        // 透過 Modbus 寫入後回讀，確認換算來回一致。
        Assert.Equal(new byte[] { 16, 0, 100, 0, 3 },
            map.Handle(station, [16, 0, 100, 0, 3, 6, 0, 1, 0, (byte)code, (byte)(min >> 8), (byte)min]));
        Assert.Equal(new short[] { min }, ReadWords(map, station, code, 1));
    }

    // 緊急操作盤的三個跳脫鍵，各自對應正確的首出原因。
    [Theory]
    [InlineData(1, Trip.ManualFuel)]
    [InlineData(2, Trip.ManualTurbine)]
    [InlineData(3, Trip.ManualBreaker)]
    public void ManualTripCause(int station, Trip expected)
    {
        var scenario = new Scenario();
        Assert.Equal(0, scenario.Execute(station, 90, 0));
        Assert.Equal(expected, scenario.Sim.Unit.Plc.FirstOut);
    }
}
