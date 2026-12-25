using Larasharp.Tests.Support.Tenancy;
using System.Net.WebSockets;
using Xunit;

namespace Larasharp.Tests.Unit.Tenancy.Cells.Router;

/// <summary>Stops a router that has work, in the order that a load balancer needs.</summary>
public sealed class RouterStopTests
{
    private const string Host = "aa.example.com";

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ReadinessFailsFirstAndOpenRequestsFinish()
    {
        var (started, mayEnd) = (new TaskCompletionSource(), new TaskCompletionSource());
        var cell = await TestCell.StartAsync(async context =>
        {
            if (context.Request.Path == "/slow")
            {
                started.SetResult();
                await mayEnd.Task.ConfigureAwait(false);
            }

            await context.Response.WriteAsync("done").ConfigureAwait(false);
        }).ConfigureAwait(true);
        await using var cellLifetime = cell.ConfigureAwait(true);
        var router = await RouterApp.ServeAsync(cell.Address, ("ROUTER_STOP_DELAY_SECONDS", "3")).ConfigureAwait(true);
        await using var lifetime = router.ConfigureAwait(true);
        var slow = router.GetAsync(Host, "/slow");
        await started.Task.WaitAsync(TimeSpan.FromSeconds(20), Token).ConfigureAwait(true);

        var stop = router.Web.StopAsync(CancellationToken.None);
        Assert.Equal(503, (await router.GetAsync("127.0.0.1", "/health/ready").ConfigureAwait(true)).Status);
        Assert.Equal((200, "done"), await router.GetAsync(Host, "/").ConfigureAwait(true));
        await WaitUntilClosedAsync(router).ConfigureAwait(true);

        Assert.False(stop.IsCompleted);
        mayEnd.SetResult();
        Assert.Equal((200, "done"), await slow.ConfigureAwait(true));
        await stop.WaitAsync(TimeSpan.FromSeconds(20), Token).ConfigureAwait(true);
    }

    /// <summary>A socket never ends alone, and must not use up the time that other requests have.</summary>
    [Fact]
    public async Task OpenSocketDoesNotHoldTheStop()
    {
        var cell = await TestCell.StartAsync(static async context =>
        {
            using var socket = await context.WebSockets.AcceptWebSocketAsync().ConfigureAwait(false);
            await Task.Delay(Timeout.Infinite, context.RequestAborted).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }).ConfigureAwait(true);
        await using var cellLifetime = cell.ConfigureAwait(true);
        var router = await RouterApp.ServeAsync(cell.Address).ConfigureAwait(true);
        await using var lifetime = router.ConfigureAwait(true);
        using var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Host", Host);
        await socket.ConnectAsync(new UriBuilder(router.Address) { Scheme = "ws" }.Uri, Token).ConfigureAwait(true);

        await router.Web.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20), Token).ConfigureAwait(true);

        await Assert.ThrowsAsync<WebSocketException>(() => socket.ReceiveAsync(new byte[1], Token)).ConfigureAwait(true);
    }

    [Fact]
    public async Task RequestThatNeverEndsStopsAtTheLimit()
    {
        var started = new TaskCompletionSource();
        var cell = await TestCell.StartAsync(async context =>
        {
            started.SetResult();
            await Task.Delay(Timeout.Infinite, context.RequestAborted).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }).ConfigureAwait(true);
        await using var cellLifetime = cell.ConfigureAwait(true);
        var router = await RouterApp.ServeAsync(cell.Address, ("ROUTER_STOP_LIMIT_SECONDS", "1")).ConfigureAwait(true);
        await using var lifetime = router.ConfigureAwait(true);
        var endless = router.GetAsync(Host, "/");
        await started.Task.WaitAsync(TimeSpan.FromSeconds(20), Token).ConfigureAwait(true);

        await router.Web.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(20), Token).ConfigureAwait(true);

        await Assert.ThrowsAnyAsync<HttpRequestException>(() => endless).ConfigureAwait(true);
    }

    private static async Task WaitUntilClosedAsync(RouterApp router)
    {
        while (true)
        {
            try
            {
                using var client = new System.Net.Sockets.TcpClient();
                await client.ConnectAsync("127.0.0.1", router.Address.Port, Token).ConfigureAwait(true);
                await Task.Delay(50, Token).ConfigureAwait(true);
            }
            catch (System.Net.Sockets.SocketException)
            {
                return;
            }
        }
    }
}
