using Larasharp.Framework.Tenancy;
using Larasharp.Tests.Support.Broadcasting;
using Larasharp.Tests.Support.Tenancy;
using System.Net.WebSockets;
using Xunit;

namespace Larasharp.Tests.Feature.Tenancy;

/// <summary>Sends requests to tenants that this installation serves, holds, or does not serve.</summary>
public sealed class TenantGateRequestTests
{
    private static readonly string[] Hosts = ["aa.example.com", "bb.example.com"];

    private static CancellationToken Token => TenancyWorkspace.Token;

    [Fact]
    public Task RequestOfAHeldTenantWaits() => RunAsync(null, async (app, gate) =>
    {
        await gate.OpenAsync(app.Web.Services, "aa", "bb").ConfigureAwait(true);
        Assert.Equal("aa:aa", await app.GetAsync("aa.example.com", "/tenant").ConfigureAwait(true));

        await gate.HoldAsync(app.Web.Services, "aa").ConfigureAwait(true);
        await gate.MoveAwayAsync(app.Web.Services, "bb").ConfigureAwait(true);

        foreach (var host in Hosts)
        {
            var (status, body, response) = await app.SendAsync("GET", host, "/tenant").ConfigureAwait(true);
            using var lifetime = response;
            Assert.Equal(503, status);
            Assert.NotNull(response.Headers.RetryAfter);
            Assert.DoesNotContain("installation", body, StringComparison.Ordinal);
        }

        Assert.Equal("ok", await app.GetAsync("aa.example.com", "/health").ConfigureAwait(true));
        Assert.Equal("none", await app.GetAsync("admin.example.com", "/central").ConfigureAwait(true));
        await gate.OpenAsync(app.Web.Services, "aa").ConfigureAwait(true);
        Assert.Equal("aa:aa", await app.GetAsync("aa.example.com", "/tenant").ConfigureAwait(true));
    });

    /// <summary>The first registered callback runs last, so work that the endpoint registered is still counted.</summary>
    [Theory]
    [InlineData("/gate/callback", 200)]
    [InlineData("/gate/failure", 500)]
    public Task RequestIsCountedUntilItsCallbacksEnd(string path, int expected)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        return RunAsync(web => web.Use((context, next) =>
        {
            if (!context.Request.Path.StartsWithSegments("/gate", StringComparison.Ordinal))
                return next(context);
            context.Response.OnCompleted(async () =>
            {
                started.SetResult();
                await release.Task.ConfigureAwait(false);
            });
            context.Response.StatusCode = expected;
            return expected == 500 ? throw new InvalidOperationException("broken") : context.Response.WriteAsync("done", Token);
        }), async (app, gate) =>
        {
            await gate.OpenAsync(app.Web.Services, "aa").ConfigureAwait(true);
            Assert.Equal(expected == 200 ? "done" : "500", await app.GetAsync("aa.example.com", path).ConfigureAwait(true));
            await started.Task.WaitAsync(TimeSpan.FromSeconds(30), Token).ConfigureAwait(true);

            await gate.HoldAsync(app.Web.Services, "aa").ConfigureAwait(true);
            Assert.True(await gate.IsBusyAsync(app.Web.Services, "aa").ConfigureAwait(true));
            release.SetResult();
            await WaitUntilIdleAsync(app, gate).ConfigureAwait(true);
        });
    }

    /// <summary>The tenant is held after the pipeline ended and before the server calls the callback.</summary>
    [Fact]
    public Task HeldTenantStillRunsTheCallbacksOfItsRequest()
    {
        var called = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        return RunAsync(
            web => web.Use((HttpContext context, RequestDelegate _) =>
            {
                context.Response.OnCompleted(() =>
                {
                    called.SetResult();
                    return Task.CompletedTask;
                });
                return Task.CompletedTask;
            }),
            async (app, gate) =>
            {
                await app.GetAsync("aa.example.com", "/gate").ConfigureAwait(true);
                await called.Task.WaitAsync(TimeSpan.FromSeconds(10), Token).ConfigureAwait(true);
                await WaitUntilIdleAsync(app, gate).ConfigureAwait(true);
            },
            (web, gate) => web.Use(async (context, next) =>
            {
                await gate.OpenAsync(context.RequestServices, "aa").ConfigureAwait(false);
                await next(context).ConfigureAwait(false);
                await gate.HoldAsync(context.RequestServices, "aa").ConfigureAwait(false);
            }));
    }

    [Fact]
    public Task AbortedRequestLeavesTheCount()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        return RunAsync(web => web.Use(async (context, next) =>
        {
            if (context.Request.Path != "/gate/slow")
            {
                await next(context).ConfigureAwait(false);
                return;
            }

            started.SetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, context.RequestAborted).ConfigureAwait(false);
        }), async (app, gate) =>
        {
            await gate.OpenAsync(app.Web.Services, "aa").ConfigureAwait(true);
            using var http = new HttpClient { BaseAddress = new Uri(app.Web.Urls.Single()) };
            using var abort = CancellationTokenSource.CreateLinkedTokenSource(Token);
            http.DefaultRequestHeaders.Host = "aa.example.com";
            var sending = http.GetAsync(new Uri("/gate/slow", UriKind.Relative), abort.Token);
            await started.Task.WaitAsync(TimeSpan.FromSeconds(30), Token).ConfigureAwait(true);
            Assert.True(await gate.IsBusyAsync(app.Web.Services, "aa").ConfigureAwait(true));

            await abort.CancelAsync().ConfigureAwait(true);

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => sending).ConfigureAwait(true);
            await WaitUntilIdleAsync(app, gate).ConfigureAwait(true);
        });
    }

    /// <summary>The tenant is held in the middle of a response, which still reaches its last byte.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task StreamIsCountedUntilItsLastByteOrItsAbort(bool isAborted)
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        return RunAsync(web => web.Use(async (HttpContext context, RequestDelegate _) =>
        {
            await context.Response.WriteAsync("first ", context.RequestAborted).ConfigureAwait(false);
            await context.Response.Body.FlushAsync(context.RequestAborted).ConfigureAwait(false);
            await release.Task.WaitAsync(context.RequestAborted).ConfigureAwait(false);
            await context.Response.WriteAsync("last", context.RequestAborted).ConfigureAwait(false);
        }), async (app, gate) =>
        {
            await gate.OpenAsync(app.Web.Services, "aa").ConfigureAwait(true);
            using var http = new HttpClient { BaseAddress = new Uri(app.Web.Urls.Single()) };
            http.DefaultRequestHeaders.Host = "aa.example.com";
            var stream = await http.GetStreamAsync(new Uri("/gate/stream", UriKind.Relative), Token).ConfigureAwait(true);
            await using var streamLifetime = stream.ConfigureAwait(true);
            var first = new byte["first ".Length];
            await stream.ReadExactlyAsync(first, Token).ConfigureAwait(true);

            await gate.HoldAsync(app.Web.Services, "aa").ConfigureAwait(true);
            Assert.True(await gate.IsBusyAsync(app.Web.Services, "aa").ConfigureAwait(true));

            if (isAborted)
            {
                await stream.DisposeAsync().ConfigureAwait(true);
            }
            else
            {
                release.SetResult();
                using var reader = new StreamReader(stream);
                Assert.Equal("last", await reader.ReadToEndAsync(Token).ConfigureAwait(true));
            }
            await WaitUntilIdleAsync(app, gate).ConfigureAwait(true);
        });
    }

    [Fact]
    public async Task SocketOfAHeldTenantIsClosedAndCountedUntilThen()
    {
        var workspace = await TenancyWorkspace.CreateAsync(environment: TenantBroadcastServer.Environment).ConfigureAwait(true);
        await using var workspaceLifetime = workspace.ConfigureAwait(true);
        await workspace.CreateTenantsAsync("aa").ConfigureAwait(true);
        var gate = new TenantGateModule();
        var app = await TenantBroadcastServer.StartAsync(workspace, gate).ConfigureAwait(true);
        await using var appLifetime = app.ConfigureAwait(true);
        await gate.OpenAsync(app.Web.Services, "aa").ConfigureAwait(true);
        using var socket = new ClientWebSocket();
        socket.Options.SetRequestHeader("Host", "aa.example.com");
        var (_, address) = BroadcastTestHost.GetServerEndpoints(app.Web, TenantBroadcastServer.AppKey);
        await socket.ConnectAsync(address, Token).ConfigureAwait(true);
        await BroadcastTestHost.ReceiveJsonAsync(socket, Token).ConfigureAwait(true);
        Assert.True(await gate.IsBusyAsync(app.Web.Services, "aa").ConfigureAwait(true));

        await gate.HoldAsync(app.Web.Services, "aa").ConfigureAwait(true);

        var buffer = new byte[4096];
        WebSocketReceiveResult received;
        do
            received = await socket.ReceiveAsync(buffer, Token).WaitAsync(TimeSpan.FromSeconds(30), Token).ConfigureAwait(true);
        while (received.MessageType != WebSocketMessageType.Close);
        Assert.Equal(4101, (int)socket.CloseStatus!.Value);
        await socket.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, Token).ConfigureAwait(true);
        await WaitUntilIdleAsync(app, gate).ConfigureAwait(true);
    }

    private static async Task RunAsync(
        Action<IApplicationBuilder>? inTenant,
        Func<TenancyWebApp, TenantGateModule, Task> test,
        Action<IApplicationBuilder, TenantGateModule>? beforeTenancy = null)
    {
        var workspace = await TenancyWorkspace.CreateAsync().ConfigureAwait(true);
        await using var workspaceLifetime = workspace.ConfigureAwait(true);
        await workspace.CreateTenantsAsync("aa", "bb").ConfigureAwait(true);
        var gate = new TenantGateModule();
        var app = await TenancyWebApp.StartAsync(
            workspace,
            middleware: web =>
            {
                beforeTenancy?.Invoke(web, gate);
                web.UseTenancy();
                inTenant?.Invoke(web);
            },
            modules: gate).ConfigureAwait(true);
        await using var appLifetime = app.ConfigureAwait(true);
        await test(app, gate).ConfigureAwait(true);
    }

    private static async Task WaitUntilIdleAsync(TenancyWebApp app, TenantGateModule gate)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(Token);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        while (await gate.IsBusyAsync(app.Web.Services, "aa").ConfigureAwait(true))
            await Task.Delay(TimeSpan.FromMilliseconds(20), limit.Token).ConfigureAwait(true);
    }
}
