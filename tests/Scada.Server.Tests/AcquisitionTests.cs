using System.Net;
using System.Net.Sockets;
using Scada.Server.Acquisition;
using Shared;
using static System.Buffers.Binary.BinaryPrimitives;

namespace Scada.Server.Tests;

public class AcquisitionTests
{
    [Fact]
    public async Task ConvertsSignedUnsignedAndPackedInputs()
    {
        var tags = await Poll();
        Assert.Equal(45, tags.Count);
        Assert.Equal(-400, tags["LT-101"].Value);
        Assert.Equal(Quality.Good, tags["LT-101"].Quality);
        Assert.Equal(-50, tags["PT-103"].Value);
        Assert.Equal(-12.5, tags["LIC-101.SP"].Value);
        Assert.Equal(10.2, tags["PIC-102.SP"].Value);
        Assert.Equal(3600, tags["ST-201"].Value);
        Assert.Equal(0.12, tags["PT-202"].Value);
        Assert.Equal(-2.5, tags["QT-301"].Value);
        Assert.Equal(1, tags["BFP-101B"].Value);
        Assert.Equal(0, tags["BFP-101A"].Value);
        Assert.Equal(18, tags["FIRST_OUT"].Value);
        Assert.Equal(10, tags["SPEED"].Value);
        Assert.Equal(130.1, tags["JT-301"].Value);
        Assert.Equal(Quality.OutOfRange, tags["JT-301"].Quality);
        Assert.All(tags.Values.Where(t => t.Tag != "JT-301"), t => Assert.Equal(Quality.Good, t.Quality));
    }

    [Fact]
    public async Task MidScanDisconnectOnlyInvalidatesAffectedStation()
    {
        var tags = await Poll(disconnectTurbine: true);
        Assert.Equal(45, tags.Count);
        Assert.All(tags.Values.Where(t => t.Station == 2), t =>
        {
            Assert.Null(t.Value);
            Assert.Equal(Quality.Bad, t.Quality);
        });
        Assert.Equal(Quality.Good, tags["LT-101"].Quality);
        Assert.Equal(Quality.Good, tags["JIC-301.SP"].Quality);
    }

    static async Task<Dictionary<string,Reading>> Poll(bool disconnectTurbine = false)
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        // 這裡驗證位址與換算，不是逾時，因此放寬上限，避免較慢的 CI 機器誤判。
        var collector = new Collector(((IPEndPoint)listener.LocalEndpoint).Port, timeoutMs: 5000);
        var stations = Enumerable.Range(1, 3).Select(_ => Respond(listener, disconnectTurbine, timeout.Token)).ToArray();
        var readings = await Task.Run(collector.Read);
        await Task.WhenAll(stations);
        return readings.ToDictionary(r => r.Tag);
    }

    // 以獨立的測試伺服器驗證實際位址、站號和網路位元組順序。
    static async Task Respond(TcpListener listener, bool disconnectTurbine, CancellationToken stop)
    {
        using var client = await listener.AcceptTcpClientAsync(stop);
        using var stream = client.GetStream();
        byte[] request = new byte[12];
        while (true)
        {
            try { await stream.ReadExactlyAsync(request, stop); }
            catch (EndOfStreamException) { return; }
            byte station = request[6], fc = request[7];
            int start = ReadUInt16BigEndian(request.AsSpan(8));
            int count = ReadUInt16BigEndian(request.AsSpan(10));
            if (station == 2 && fc == 2 && disconnectTurbine) return;
            Assert.True(fc is 2 or 4);
            byte[] payload;
            if (fc == 2)
            {
                Assert.Equal(0, start);
                Assert.Equal(station switch { 1 => 6, 2 => 3, _ => 2 }, count);
                payload = [0b0010_0010];
            }
            else
            {
                int[] values = (station, start) switch
                {
                    (1,0) => [-4000,1100,1000,5400,3600,3600,-50,250,28000,2000,0,0,0],
                    (1,20) => [-125,1020,5400,250],
                    (1,110) => [18,1,0,10],
                    (_,102) => [0],
                    (2,0) => [36000,600,120,45,750,820],
                    (3,0) => [1301,-25,1380,4270,6000,950],
                    (3,20) => [1000],
                    _ => throw new InvalidOperationException()
                };
                Assert.Equal(values.Length, count);
                payload = new byte[count * 2];
                for (int i = 0; i < count; i++)
                    WriteUInt16BigEndian(payload.AsSpan(i * 2), unchecked((ushort)values[i]));
            }
            request[5] = (byte)(payload.Length + 3);
            request[8] = (byte)payload.Length;
            byte[] response = [.. request[..9], .. payload];
            await stream.WriteAsync(response, stop);
        }
    }
}
