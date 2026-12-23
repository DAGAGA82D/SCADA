using System.Net;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FluentModbus;

namespace Plant.Station;

public partial class MainWindow : Window
{
    static readonly string[] Causes = ["正常", "汽鼓水位過低", "汽鼓水位過高", "爐膛高壓", "爐膛低壓",
        "失去火焰", "送風機停止", "引風機停止", "燃氣低壓", "汽機超速", "冷凝器高壓", "油壓過低",
        "振動過大", "發電機保護", "手動燃料跳脫", "手動汽機跳脫", "斷路器意外開啟", "量測失效", "手動斷路器跳脫"];
    readonly CancellationTokenSource stop = new();
    bool sending;
    ushort sequence = (ushort)Random.Shared.Next(1,65535);

    public MainWindow()
    {
        InitializeComponent();
        Loaded += Poll;
        Closed += (_, _) => stop.Cancel();
    }

    static ModbusTcpClient Connect()
    {
        var client = new ModbusTcpClient { ConnectTimeout = 500, ReadTimeout = 500, WriteTimeout = 500 };
        try
        {
            client.Connect(new IPEndPoint(IPAddress.Loopback,15020), ModbusEndianness.BigEndian);
            return client;
        }
        catch { client.Dispose(); throw; }
    }

    static (string state,string values,string detail,bool warning,bool electrical) Read()
    {
        using var client = Connect();
        ushort[] ReadWords(int id,int start,int count) => client.ReadInputRegisters<ushort>(id,start,count).ToArray();
        var b = ReadWords(1,0,3);
        var t = ReadWords(2,0,2);
        string power;
        bool breakerClosed = false;
        try
        {
            power = $"{(short)ReadWords(3,0,1)[0]/10.0:F1}";
            breakerClosed = (client.ReadDiscreteInputs(3,0,1)[0] & 1) != 0;
        }
        catch (ModbusException) { power = "失效"; }
        var bits = client.ReadDiscreteInputs(1,0,6)[0];
        var info = ReadWords(1,110,4);
        // 電氣站失聯時看不到斷路器，不能只憑「沒有跳機」就說併網。
        bool electrical = power != "失效";
        string state = info[0] != 0 ? $"已跳機　首出原因　{Causes[info[0]]}"
            : !electrical ? "斷路器狀態未知　電氣站失聯"
            : breakerClosed ? "併網運轉" : "斷路器開啟";
        if (info[1] != 0) state += "　⚠ 水位偏差";
        if (info[2] != 0) state += "　⚠ 冷凝器高壓";
        string values = $"功率 {power} MW    水位 {(short)b[0]/10.0:F1} mm    主汽壓 {b[2]/100.0:F2} MPa    轉速 {t[0]/10.0:F1} rpm";
        string pump = (bits & 48) == 48 ? "A＋B 運轉" : (bits & 16) != 0 ? "A 運轉" : (bits & 32) != 0 ? "B 運轉" : "全停";
        return ($"{state}    ·    {info[3]} ×", values,
            $"給水泵 {pump}　　冷凝器 {t[1]/100.0:F1} kPa",
            !breakerClosed || info[0]+info[1]+info[2] != 0, electrical);
    }

    async void Poll(object sender, RoutedEventArgs args)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(500));
        try
        {
            do
            {
                try
                {
                    var snapshot = await Task.Run(Read);
                    State.Text = snapshot.state;
                    State.Foreground = snapshot.warning ? Brushes.Firebrick : Brushes.DarkSlateGray;
                    Values.TextDecorations = null;
                    Values.Text = snapshot.values;
                    Detail.Text = snapshot.detail;
                    Controls.IsEnabled = !sending;
                    BreakerTrip.IsEnabled = snapshot.electrical; // 指令送不到電氣站時停用
                }
                catch (Exception error)
                {
                    Controls.IsEnabled = false;
                    Cover.IsChecked = false;
                    State.Text = "通訊失效　請確認模擬器已使用 --live 啟動";
                    State.Foreground = Brushes.Firebrick;
                    Values.TextDecorations = TextDecorations.Strikethrough;
                    Detail.Text = error.Message;
                }
            } while (await timer.WaitForNextTickAsync(stop.Token));
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    async void Send(object sender, RoutedEventArgs args)
    {
        if (sending || sender is not Button button) return;
        var fields = ((string)button.Tag).Split(',').Select(ushort.Parse).ToArray();
        if (fields[1] == 90 && Cover.IsChecked != true) return;
        Cover.IsChecked = false;
        sending = true;
        Controls.IsEnabled = false;
        ushort seq = ++sequence;
        Result.Text = "等待控制器確認…";
        try
        {
            int result = await Task.Run(() =>
            {
                using var client = Connect();
                client.WriteMultipleRegisters<ushort>(fields[0],100,[seq,fields[1],fields[2]]);
                var reply = client.ReadInputRegisters<ushort>(fields[0],100,2);
                return reply[0] == seq ? (int)reply[1] : -1;
            });
            Result.Text = result switch
            {
                0 => $"已接受　{button.Content}",
                1 => "超出允許範圍",
                2 => "連鎖禁止，請先重置機組",
                3 => "指令碼無效",
                _ => "結果未知，請確認機組狀態"
            };
        }
        catch (Exception) { Result.Text = "結果未知，請確認連線及機組狀態。未自動重送。"; }
        finally { sending = false; }
    }
}
