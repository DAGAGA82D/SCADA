using System.Net;
using System.Net.Sockets;
using static System.Buffers.Binary.BinaryPrimitives;

// idleTimeout 只有測試需要改短；平常不填，使用預設的 30 秒。
public sealed class LocalServer(int port, TimeSpan? idleTimeout = null) : IDisposable
{
    // 本專案的用戶端每次輪詢或下指令都開新連線，30 秒沒有完成一個請求就視為閒置。
    readonly TimeSpan idleLimit = idleTimeout ?? TimeSpan.FromSeconds(30);
    // 停止時最多等連線結束的時間，避免一條卡住的連線讓程式關不掉。
    static readonly TimeSpan stopLimit = TimeSpan.FromSeconds(2);
    // 處理中的連線。只有 Accept 會修改；Run 等 Accept 結束後才讀取，所以不需要鎖。
    readonly List<Task> connections = [];
    readonly TcpListener listener = new(IPAddress.Loopback, port);
    readonly Registers map = new();
    public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;

    public async Task Run(CancellationToken stop)
    {
        listener.Start();
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
        // closing 在外部要求停止，或 Run 因錯誤結束時都會取消，確保連線不會留在背景。
        using var closing = CancellationTokenSource.CreateLinkedTokenSource(stop);
        var accept = Accept(closing.Token);
        try
        {
            while (!accept.IsCompleted && await timer.WaitForNextTickAsync(stop))
                map.Advance();
            await accept;
        }
        finally
        {
            closing.Cancel();
            // SuppressThrowing：這裡只等它結束。真正的錯誤已由上面的 try 往外丟，不要被取消例外蓋掉。
            await accept.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            try { await Task.WhenAll(connections).WaitAsync(stopLimit); }
            catch (TimeoutException) { Console.Error.WriteLine("部分 Modbus 連線未在時限內結束。"); }
        }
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
            // 先移除已結束的工作，清單才不會隨連線次數一直變長。
            connections.RemoveAll(task => task.IsCompleted);
            connections.Add(Serve(client, stop));
        }
    }

    // 所有例外都在這裡處理完，一條連線出錯不會影響模型、保護掃描或其他連線。
    async Task Serve(TcpClient client, CancellationToken stop)
    {
        using (client)
        try
        {
            using var stream = client.GetStream();
            // 外部要求停止或閒置逾時，都會取消正在等待的讀寫。
            using var idle = CancellationTokenSource.CreateLinkedTokenSource(stop);
            byte[] header = new byte[7];
            while (!stop.IsCancellationRequested)
            {
                // 每個請求重新計時，包含接收與回覆，因此只送一半就停住的用戶端也會逾時。
                idle.CancelAfter(idleLimit);
                await stream.ReadExactlyAsync(header, idle.Token);
                int length = ReadUInt16BigEndian(header.AsSpan(4));
                if (ReadUInt16BigEndian(header.AsSpan(2)) != 0 || length is < 2 or > 254) return;
                byte[] request = new byte[length-1];
                await stream.ReadExactlyAsync(request, idle.Token);
                byte[] reply = map.Handle(header[6], request);
                WriteUInt16BigEndian(header.AsSpan(4), (ushort)(reply.Length+1));
                await stream.WriteAsync(header, idle.Token);
                await stream.WriteAsync(reply, idle.Token);
            }
        }
        catch (IOException) { } // 用戶端關閉或連線中斷
        catch (OperationCanceledException) { } // 伺服器停止或閒置逾時
        // 沒預料到的錯誤留下訊息，否則例外會無聲消失，很難查原因。
        catch (Exception e) { Console.Error.WriteLine($"Modbus 連線錯誤：{e.Message}"); }
    }

    public void Dispose() => listener.Stop();
}
