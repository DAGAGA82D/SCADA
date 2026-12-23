using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Windows;
using System.Windows.Controls.Primitives;
using Shared;

namespace Scada.Hmi.Tests;

public sealed class SessionTests
{
    // 假伺服器：每次登入發一個新憑證，稽核回應可由各測試替換。
    sealed class FakeServer : HttpMessageHandler
    {
        int logins;
        public int AuditRequests;
        public int Commands;
        public TaskCompletionSource<HttpResponseMessage> CommandReply = new();
        public Func<Task<HttpResponseMessage>> Audit = () => Task.FromResult(Rows());

        public static HttpResponseMessage Rows() => new(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new[] { new AuditItem(DateTimeOffset.UtcNow, "Supervisor", "Supervisor", "登入", "成功") })
        };

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            string path = request.RequestUri!.AbsolutePath;
            if (path == "/api/audit") { AuditRequests++; return Audit(); }
            if (path == "/api/commands") { Commands++; return CommandReply.Task; }
            return Task.FromResult(path == "/api/login"
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new LoginResult($"token-{++logins}", "Supervisor")) }
                : new HttpResponseMessage(HttpStatusCode.NoContent));
        }
    }

    static void Click(ButtonBase button) => button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));

    static async Task Login(MainWindow window)
    {
        window.Username.Text = "Supervisor";
        window.Password.Password = "test";
        Click(window.SignIn);
        await Sta.Until(() => window.session != null && window.LoginButton.IsEnabled);
    }

    static async Task OpenAudit(MainWindow window)
    {
        Click(window.AuditButton);
        await Sta.Until(() => window.AuditGrid.Items.Count == 1 && window.LoginButton.IsEnabled);
    }

    static void AssertCleared(MainWindow window)
    {
        Assert.Null(window.session);
        Assert.Null(window.AuditGrid.ItemsSource);
        Assert.False(window.AuditButton.IsEnabled);
        Assert.Equal(Visibility.Collapsed, window.AuditPage.Visibility);
        Assert.Equal("登入狀態已失效，請重新登入。", window.Feedback.Text);
    }

    [Fact]
    public void ExpiredWhileConfirmingDoesNotSendCommand() => Sta.Run(async () =>
    {
        var server = new FakeServer();
        var window = new MainWindow(server);
        await Login(window);
        Click(window.ControlButton);
        var tag = new Reading("JIC-301.SP", 3, 65, "MW", Quality.Good, 30, 100);
        window.Receive(new Snapshot(DateTimeOffset.UtcNow, [tag]));
        Assert.True(window.SendCommand.IsEnabled);
        window.sessionEnds = DateTimeOffset.UtcNow;
        await window.SendConfirmed(window.session, tag, 72);
        Assert.Equal(0, server.Commands);
        AssertCleared(window);
        window.Close();
    });

    [Fact]
    public void BusyOperationLocksControlsAndDefersAuditUntilCompletion() => Sta.Run(async () =>
    {
        var server = new FakeServer();
        var window = new MainWindow(server);
        await Login(window);
        Click(window.ControlButton);
        window.Desired.Text = "72";
        var tag = new Reading("JIC-301.SP", 3, 65, "MW", Quality.Good, 30, 100);
        window.Receive(new Snapshot(DateTimeOffset.UtcNow, [tag]));
        Assert.True(window.SendCommand.IsEnabled);
        var operation = window.SendConfirmed(window.session, tag, 72);
        Assert.Equal(1, server.Commands);
        Assert.False(window.Target.IsEnabled);
        Assert.False(window.Pump.IsEnabled);
        Assert.False(window.Desired.IsEnabled);
        Assert.False(window.SendCommand.IsEnabled);
        Click(window.AuditButton);
        Assert.Equal(Visibility.Visible, window.ControlPage.Visibility);
        Assert.Equal(Visibility.Collapsed, window.AuditPage.Visibility);
        Assert.Equal("72", window.Desired.Text);
        Assert.Equal("請等待目前的操作完成。", window.Feedback.Text);
        Assert.Equal(0, server.AuditRequests);

        server.CommandReply.SetResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new { accepted = true, message = "控制器已接受" })
        });
        await operation;
        Assert.Equal("JIC-301.SP → 72　成功　控制器已接受", window.Feedback.Text);
        Assert.True(window.Target.IsEnabled);
        Assert.True(window.Pump.IsEnabled);
        Assert.True(window.Desired.IsEnabled);
        var finish = new TaskCompletionSource();
        var refresh = window.Execute(() => finish.Task);
        Click(window.AuditButton);
        Assert.Equal("請等待目前的操作完成。", window.Feedback.Text);
        finish.SetResult();
        await refresh;
        Assert.Empty(window.Feedback.Text);
        await OpenAudit(window);
        Assert.Equal(1, server.AuditRequests);
        window.Close();
    });

    [Fact]
    public void ExpiredSessionClearsAuditWithoutAskingServer() => Sta.Run(async () =>
    {
        var server = new FakeServer();
        var window = new MainWindow(server);
        await Login(window);
        Assert.InRange(window.sessionEnds - DateTimeOffset.UtcNow, TimeSpan.FromHours(7.9), TimeSpan.FromHours(8));
        await OpenAudit(window);
        window.sessionEnds = DateTimeOffset.UtcNow;
        await window.CheckSession();
        AssertCleared(window);
        Assert.Equal(1, server.AuditRequests);
    });

    [Fact]
    public void RevokedSessionClearsAuditAndIsRejectedOnlyOnce() => Sta.Run(async () =>
    {
        var server = new FakeServer();
        var window = new MainWindow(server);
        await Login(window);
        await OpenAudit(window);
        server.Audit = () => Task.FromResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
        await window.CheckSession();
        AssertCleared(window);
        await window.CheckSession();
        Assert.Equal(2, server.AuditRequests); // 開頁一次、檢查一次；失效後不再送出，稽核只多一筆拒絕。
    });

    [Fact]
    public void ServerIsCheckedOnlyWhileAuditPageIsVisible() => Sta.Run(async () =>
    {
        var server = new FakeServer();
        var window = new MainWindow(server);
        await Login(window);
        await window.CheckSession();
        Assert.Equal(0, server.AuditRequests);
        await OpenAudit(window);
        await window.CheckSession();
        Assert.Equal(2, server.AuditRequests);
        Assert.Single(window.AuditGrid.Items);
    });

    [Fact]
    public void ConnectionFailureKeepsSessionAndRows() => Sta.Run(async () =>
    {
        var server = new FakeServer();
        var window = new MainWindow(server);
        await Login(window);
        await OpenAudit(window);
        server.Audit = () => throw new HttpRequestException();
        await window.CheckSession();
        Assert.Equal(2, server.AuditRequests);
        Assert.NotNull(window.session);
        Assert.Single(window.AuditGrid.Items);
    });

    [Fact]
    public void RowsArrivingAfterSessionEndedAreDiscarded() => Sta.Run(async () =>
    {
        var reply = new TaskCompletionSource<HttpResponseMessage>();
        var server = new FakeServer { Audit = () => reply.Task };
        var window = new MainWindow(server);
        await Login(window);
        Click(window.AuditButton);
        await Sta.Until(() => server.AuditRequests == 1);
        window.sessionEnds = DateTimeOffset.UtcNow;
        await window.CheckSession();
        reply.SetResult(FakeServer.Rows());
        await Sta.Until(() => window.LoginButton.IsEnabled);
        AssertCleared(window);
    });

    [Fact]
    public void LateRejectionOfOldSessionDoesNotEndNewSession() => Sta.Run(async () =>
    {
        var reply = new TaskCompletionSource<HttpResponseMessage>();
        var server = new FakeServer { Audit = () => reply.Task };
        var window = new MainWindow(server);
        await Login(window);
        var old = window.Request("audit");
        Click(window.LoginButton); // 登出
        await Sta.Until(() => window.session == null && window.LoginButton.IsEnabled);
        await Login(window);
        reply.SetResult(new HttpResponseMessage(HttpStatusCode.Unauthorized));
        using var response = await old;
        Assert.Equal("token-2", window.session?.Token);
    });
}
