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
    readonly HubConnection hub = new HubConnectionBuilder()
        .WithUrl("http://127.0.0.1:15030/live").Build();

    public MainWindow()
    {
        InitializeComponent();
        DataContext = model;
        Target.SelectedIndex = 0;
        Loaded += MonitorAlarms;
        hub.On<Snapshot>("Snapshot", data => Dispatcher.InvokeAsync(() => { latest = data; model.Receive(data); UpdateControls(); }).Task);
        watchdog.Tick += (_, _) => { model.CheckAge(); UpdateControls(); };
        Loaded += Connect;
        Closed += async (_, _) =>
        {
            watchdog.Stop();
            stop.Cancel();
            api.Dispose();
            await hub.DisposeAsync();
        };
    }

    async void Connect(object sender, RoutedEventArgs args)
    {
        watchdog.Start();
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
