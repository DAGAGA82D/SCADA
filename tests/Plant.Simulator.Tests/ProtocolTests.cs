using FluentModbus;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

public class ProtocolTests
{
    [Fact]
    public async Task LoopbackCommands()
    {
        using var server = new LocalServer(0);
        using var stop = new CancellationTokenSource();
        var task = server.Run(stop.Token);
        using var client = new ModbusTcpClient();
        try
        {
            client.Connect(new IPEndPoint(IPAddress.Loopback, server.Port), ModbusEndianness.BigEndian);
            ushort Read(int station, int address) => client.ReadInputRegisters<ushort>(station,address,1)[0];
            void Send(int station, ushort code, short parameter) =>
                client.WriteMultipleRegisters<ushort>(station,100,[42,code,unchecked((ushort)parameter)]);
            Assert.Equal(36000, Read(2,0));
            Assert.Equal(-50, (short)Read(1,6));
            Send(1,20,-125);
            Assert.Equal(-125, (short)Read(1,20));
            Send(3,20,11100);
            Assert.Equal(42, Read(3,100));
            Assert.Equal(1, Read(3,101));
            Assert.Equal(1, Read(3,102));
            Assert.Equal(1000, Read(3,20));
            Send(3,20,700);
            Assert.Equal(700, Read(3,20));
            Send(2,90,0);
            Assert.Equal(1, client.ReadDiscreteInputs(1,0,1)[0]);
            Assert.Equal(0, client.ReadDiscreteInputs(3,0,1)[0]);
            Send(3,20,900);
            Assert.Equal(2, Read(3,101));
            Assert.Equal(700, Read(3,20));
            Send(1,99,0);
            Assert.Equal(0, Read(1,110));
            Assert.Equal(1000, Read(3,20));
        }
        finally
        {
            stop.Cancel();
            try { await task; } catch (OperationCanceledException) { }
        }
    }

    // 情境 6 讓冷凝器壓力（站 2 位址 1）每模擬秒上升 1 kPa，10 倍速時實際約 0.1 秒就上升 1 kPa。
    // 壓力有上升，才證明伺服器迴圈真的在推進模型；轉速等固定不變的值無法證明。
    static async Task AssertModelAdvances(LocalServer server)
    {
        using var client = new ModbusTcpClient();
        client.Connect(new IPEndPoint(IPAddress.Loopback, server.Port), ModbusEndianness.BigEndian);
        ushort Pressure() => client.ReadInputRegisters<ushort>(2,1,1)[0];
        client.WriteMultipleRegisters<ushort>(1,100,[1,98,10]);
        client.WriteMultipleRegisters<ushort>(1,100,[2,97,6]);
        int target = Pressure() + 200; // 上升 2 kPa
        // 用期限而不是固定等待：正常時很快結束，電腦忙碌時也不會誤判。
        var limit = Stopwatch.StartNew();
        while (Pressure() < target)
        {
            Assert.True(limit.Elapsed < TimeSpan.FromSeconds(5), "冷凝器壓力沒有上升，模型已停止");
            await Task.Delay(20);
        }
    }

    static async Task<Socket> Connect(LocalServer server)
    {
        var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
        await socket.ConnectAsync(IPAddress.Loopback, server.Port);
        return socket;
    }

    // 收到 0 位元組代表伺服器已正常關閉連線；5 秒內沒關閉就失敗。
    static async Task AssertClosed(Socket socket) =>
        Assert.Equal(0, await socket.ReceiveAsync(new byte[1]).WaitAsync(TimeSpan.FromSeconds(5)));

    // 完全不送資料，或請求只送一半的用戶端，逾時後都要被關閉，且模型不受影響。
    [Theory]
    [InlineData(0)]
    [InlineData(3)]
    public async Task ClosesIdleConnection(int bytesSent)
    {
        using var server = new LocalServer(0, TimeSpan.FromMilliseconds(500));
        using var stop = new CancellationTokenSource();
        var task = server.Run(stop.Token);
        try
        {
            using var socket = await Connect(server);
            if (bytesSent > 0) await socket.SendAsync(new byte[bytesSent]);
            await AssertClosed(socket);
            await AssertModelAdvances(server);
        }
        finally
        {
            stop.Cancel();
            try { await task; } catch (OperationCanceledException) { }
        }
    }

    // 每個請求重新計時：持續使用的連線，總時間超過閒置上限也不能被關閉。
    [Fact]
    public async Task KeepsActiveConnection()
    {
        // 五次共 6 秒，超過 5 秒上限。每次只間隔 1.2 秒，留餘裕給較慢的 CI 機器。
        using var server = new LocalServer(0, TimeSpan.FromSeconds(5));
        using var stop = new CancellationTokenSource();
        var task = server.Run(stop.Token);
        try
        {
            using var client = new ModbusTcpClient { ReadTimeout = 5000 };
            client.Connect(new IPEndPoint(IPAddress.Loopback, server.Port), ModbusEndianness.BigEndian);
            for (int i = 0; i < 6; i++)
            {
                Assert.Equal(36000, client.ReadInputRegisters<ushort>(2,0,1)[0]);
                await Task.Delay(1200);
            }
        }
        finally
        {
            stop.Cancel();
            try { await task; } catch (OperationCanceledException) { }
        }
    }

    // 停止時不必等到 30 秒閒置逾時，Run 會先收掉還開著的連線再結束。
    [Fact]
    public async Task StopClosesOpenConnections()
    {
        using var server = new LocalServer(0);
        using var stop = new CancellationTokenSource();
        var task = server.Run(stop.Token);
        using var socket = await Connect(server);
        // 先完成一次請求，確定伺服器已接受這條連線。
        await socket.SendAsync(new byte[] { 0, 1, 0, 0, 0, 6, 2, 4, 0, 0, 0, 1 });
        // 回覆固定 11 位元組，可能分批送達，要全部讀完，後面才能判斷連線是否關閉。
        using var stream = new NetworkStream(socket);
        await stream.ReadExactlyAsync(new byte[11]);
        stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task.WaitAsync(TimeSpan.FromSeconds(5)));
        await AssertClosed(socket);
    }

    // 用戶端連上後立刻以 RST 中斷，模擬異常斷線。伺服器與模型必須繼續運轉。
    [Fact]
    public async Task SurvivesAbortedConnections()
    {
        using var server = new LocalServer(0);
        using var stop = new CancellationTokenSource();
        var task = server.Run(stop.Token);
        try
        {
            for (int i = 0; i < 200; i++)
            {
                using var socket = new Socket(SocketType.Stream, ProtocolType.Tcp);
                socket.LingerState = new LingerOption(true, 0); // 關閉時送 RST，而不是正常結束
                socket.Connect(IPAddress.Loopback, server.Port);
            }
            // 連線依先後順序接受，下面的新連線有回應時，前面 200 條都已處理過。
            await AssertModelAdvances(server);
            Assert.False(task.IsCompleted, "伺服器已停止");
        }
        finally
        {
            stop.Cancel();
            try { await task; } catch (OperationCanceledException) { }
        }
    }

    [Theory]
    [InlineData(3, 30, 0)]
    [InlineData(4, 350, 1)]
    [InlineData(5, 110, 0)]
    [InlineData(6, 220, 10)]
    [InlineData(7, 50, 16)]
    public void InstructorScenarios(short fault, int ticks, int first)
    {
        var scenario = new Scenario();
        Assert.Equal(0, scenario.Execute(1,97,fault));
        for (int i = 0; i < ticks; i++) scenario.Tick();
        var plc = scenario.Sim.Unit.Plc;
        Assert.Equal(first, (int)plc.FirstOut);
        if (fault == 3) Assert.True(plc.PumpB);
        if (fault == 5) Assert.True(plc.Deviation);
        if (fault == 6) Assert.True(plc.VacuumAlarm);
    }

    // T05 在低負載也要出現偏差警報，且機組不跳機。
    [Theory]
    [InlineData(100)]
    [InlineData(50)]
    [InlineData(30)]
    public void FrozenTransmitterAlarmsAtAnyLoad(int loadMW)
    {
        var scenario = new Scenario();
        Assert.Equal(0, scenario.Execute(3, 20, (short)(loadMW * 10)));
        for (int i = 0; i < 2000 * 10; i++) scenario.Tick(); // 等升降載完成
        Assert.Equal(0, scenario.Execute(1, 97, 5));
        bool alarmed = false;
        for (int i = 0; i < 120 * 10; i++)
        {
            scenario.Tick();
            alarmed |= scenario.Sim.Unit.Plc.Deviation;
        }
        var plc = scenario.Sim.Unit.Plc;
        Assert.True(alarmed);
        Assert.False(plc.Tripped);
        Assert.False(plc.PumpAFailed); // 給水已恢復
        Assert.InRange(scenario.Sim.Unit.Boiler.LevelMm, -20, 20); // 水位已拉回
    }

    // T05 停水期間若機組跳機，水位不再下降，給水仍必須恢復。
    [Fact]
    public void FrozenTransmitterFeedRestoresAfterTrip()
    {
        var scenario = new Scenario();
        Assert.Equal(0, scenario.Execute(1, 97, 5));
        for (int i = 0; i < 20; i++) scenario.Tick();
        Assert.Equal(0, scenario.Execute(1, 90, 0));
        scenario.Tick();
        Assert.False(scenario.Sim.Unit.Plc.PumpAFailed);
    }

    [Fact]
    public void InvalidWrites()
    {
        var map = new Registers();
        Assert.Equal(new byte[]{134,1},map.Handle(1,[6,0,100,0,0]));
        Assert.Equal(new byte[]{144,2},map.Handle(1,[16,0,99,0,3,6,0,1,0,90,0,0]));
        Assert.Equal(new byte[]{144,3},map.Handle(1,[16,0,100,0,3,6]));
    }
}
