using System.Net;
using System.Net.Sockets;
using static System.Buffers.Binary.BinaryPrimitives;

public sealed class LocalServer(int port) : IDisposable
{
    readonly TcpListener listener = new(IPAddress.Loopback, port);
    readonly Registers map = new();
    public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;

    public async Task Run(CancellationToken stop)
    {
        listener.Start();
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
        var accept = Accept(stop);
        while (!accept.IsCompleted && await timer.WaitForNextTickAsync(stop))
            map.Advance();
        await accept;
    }

    async Task Accept(CancellationToken stop)
    {
        while (!stop.IsCancellationRequested)
        {
            TcpClient client;
            try { client = await listener.AcceptTcpClientAsync(stop); }
            // 連線錯誤只影響那一條連線，不能讓它結束整個程序，否則模型與跳機保護也會跟著停止。
            // 用戶端在連線建立途中中斷（ConnectionReset）很常見，立即等下一個連線。
            catch (SocketException e) when (e.SocketErrorCode == SocketError.ConnectionReset) { continue; }
            // 其他錯誤可能持續發生，等 50 毫秒再重試，避免迴圈空轉占滿 CPU。
            catch (SocketException)
            {
                await Task.Delay(50, stop);
                continue;
            }
            _ = Serve(client, stop);
        }
    }

    async Task Serve(TcpClient client, CancellationToken stop)
    {
        using (client)
        try
        {
            using var stream = client.GetStream();
            byte[] header = new byte[7];
            while (!stop.IsCancellationRequested)
            {
                await stream.ReadExactlyAsync(header, stop);
                int length = ReadUInt16BigEndian(header.AsSpan(4));
                if (ReadUInt16BigEndian(header.AsSpan(2)) != 0 || length is < 2 or > 254) return;
                byte[] request = new byte[length-1];
                await stream.ReadExactlyAsync(request, stop);
                byte[] reply = map.Handle(header[6], request);
                WriteUInt16BigEndian(header.AsSpan(4), (ushort)(reply.Length+1));
                await stream.WriteAsync(header, stop);
                await stream.WriteAsync(reply, stop);
            }
        }
        catch (IOException) { } // 用戶端關閉或連線中斷
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    public void Dispose() => listener.Stop();
}
