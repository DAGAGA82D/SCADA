using FluentModbus;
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
            await Task.Delay(300);
            Assert.False(task.IsCompleted, "伺服器已停止");
            using var client = new ModbusTcpClient();
            client.Connect(new IPEndPoint(IPAddress.Loopback, server.Port), ModbusEndianness.BigEndian);
            Assert.Equal(36000, client.ReadInputRegisters<ushort>(2,0,1)[0]);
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
