using System.Net.Http;
using System.Windows;
using System.Windows.Threading;
using Microsoft.AspNetCore.SignalR.Client;
using Shared;

namespace Scada.Hmi;

public partial class MainWindow : Window
{
    readonly Overview model = new();
    readonly CancellationTokenSource stop = new();
    readonly DispatcherTimer watchdog = new() { Interval = TimeSpan.FromMilliseconds(200) };
    readonly DispatcherTimer sessionTimer = new() { Interval = TimeSpan.FromSeconds(30) };
    readonly HubConnection hub = new HubConnectionBuilder()
        .WithUrl("http://127.0.0.1:15030/live").Build();

    public MainWindow() : this(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false }) { }

    // 測試傳入假的 handler，就能模擬伺服器回應，不必真的啟動伺服器。
    internal MainWindow(HttpMessageHandler handler)
    {
        api = new HttpClient(handler)
        {
            BaseAddress = new Uri("http://127.0.0.1:15030/api/"),
            Timeout = TimeSpan.FromSeconds(3)
        };
        InitializeComponent();
        DataContext = model;
        Target.SelectedIndex = 0;
        Loaded += MonitorAlarms;
        hub.On<Snapshot>("Snapshot", data => Dispatcher.InvokeAsync(() => Receive(data)).Task);
        watchdog.Tick += (_, _) => { model.CheckAge(); UpdateControls(); };
        sessionTimer.Tick += async (_, _) => await CheckSession();
        Loaded += Connect;
        Closed += async (_, _) =>
        {
            watchdog.Stop();
            sessionTimer.Stop();
            stop.Cancel();
            api.Dispose();
            await hub.DisposeAsync();
        };
    }

    internal void Receive(Snapshot data)
    {
        latest = data;
        model.Receive(data);
        UpdateControls();
    }

    async void Connect(object sender, RoutedEventArgs args)
    {
        watchdog.Start();
        sessionTimer.Start();
        var token = stop.Token;
        try
        {
            while (!token.IsCancellationRequested)
            {
                if (hub.State == HubConnectionState.Disconnected)
                {
                    try { await hub.StartAsync(token); }
                    catch (Exception ex) when (!token.IsCancellationRequested)
                    {
                        System.Diagnostics.Debug.WriteLine(ex.Message);
                    }
                }
                await Task.Delay(1000, token);
            }
        }
        catch (Exception) when (token.IsCancellationRequested) { }
    }
}
