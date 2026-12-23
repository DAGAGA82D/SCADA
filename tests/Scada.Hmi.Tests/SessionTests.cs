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
        public Func<Task<HttpResponseMessage>> Audit = () => Task.FromResult(Rows());

        public static HttpResponseMessage Rows() => new(HttpStatusCode.OK)
        {
            Content = JsonContent.Create(new[] { new AuditItem(DateTimeOffset.UtcNow, "Supervisor", "Supervisor", "登入", "成功") })
        };

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            string path = request.RequestUri!.AbsolutePath;
            if (path == "/api/audit") { AuditRequests++; return Audit(); }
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
