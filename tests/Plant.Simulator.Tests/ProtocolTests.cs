using FluentModbus;
using System.Net;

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

    [Fact]
    public void InvalidWrites()
    {
        var map = new Registers();
        Assert.Equal(new byte[]{134,1},map.Handle(1,[6,0,100,0,0]));
        Assert.Equal(new byte[]{144,2},map.Handle(1,[16,0,99,0,3,6,0,1,0,90,0,0]));
        Assert.Equal(new byte[]{144,3},map.Handle(1,[16,0,100,0,3,6]));
    }
}
