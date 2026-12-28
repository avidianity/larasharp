using Larasharp.App.Bootstrap;
using Larasharp.Framework.Http;
using Larasharp.Framework.Bootstrap;
using Larasharp.Tests.Support.Http;
using System.Threading.Channels;
using System.Net;
using System.Net.Sockets;
using Xunit;

namespace Larasharp.Tests.Feature.Http;

public sealed class HostPipelineTests
{
    [Fact]
    public async Task EveryResponseCarriesANewRequestIdAndTheBuildVersion()
    {
        await using var app = TestApi.Create(Widgets.Setup(options => options.BuildVersion = "3.2.1"));
        using var api = await app.StartClientAsync();
        using var first = await api.GetPathAsync("/health");
        using var second = await api.GetPathAsync("/missing");
        var firstId = first.Headers.GetValues(RequestContext.RequestIdHeader).Single();
        var secondId = second.Headers.GetValues(RequestContext.RequestIdHeader).Single();
        Assert.NotEqual(firstId, secondId);
        Assert.Equal(7, Guid.Parse(firstId).Version);
        Assert.Equal("3.2.1", first.Headers.GetValues("Larasharp-Version").Single());
        Assert.Equal("3.2.1", second.Headers.GetValues("Larasharp-Version").Single());
    }

    [Fact]
    public async Task TheVersionHeaderNameIsConfigurable()
    {
        await using var app = TestApi.Create(Widgets.Setup(options => options.VersionHeader = "Example-Version"));
        using var api = await app.StartClientAsync();
        using var response = await api.GetPathAsync("/health");
        Assert.True(response.Headers.Contains("Example-Version"));
        Assert.False(response.Headers.Contains("Larasharp-Version"));
    }

    [Fact]
    public async Task ApplicationMiddlewareRunsAfterRoutingBeforeCallerLimits()
    {
        var setup = Widgets.Setup(options =>
        {
            options.RateLimits["api"] = 1;
            options.Caller = context => (string)context.Items["caller"]!;
        }) with
        {
            Middleware = pipeline => pipeline.Use((context, next) =>
            {
                context.Items["caller"] = context.GetEndpoint()!.DisplayName!;
                return next(context);
            }),
        };
        await using var app = TestApi.Create(setup);
        using var api = await app.StartClientAsync();
        using var first = await api.GetPathAsync("/health");
        using var other = await api.GetPathAsync("/health/ready");
        using var duplicate = await api.GetPathAsync("/health");
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, other.StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, duplicate.StatusCode);
    }

    [Fact]
    public async Task ReadinessReportsEachDependency()
    {
        var check = new SwitchCheck(healthy: true);
        await using var app = TestApi.Create(Widgets.Setup(services: services =>
            services.AddHealthChecks().AddCheck("database", check)));
        using var api = await app.StartClientAsync();
        using var ready = await api.GetPathAsync("/health/ready");
        var body = await TestApi.ReadAsync(ready);
        Assert.Equal(HttpStatusCode.OK, ready.StatusCode);
        Assert.Equal("ok", body["checks"]?["database"]?.GetValue<string>());
        check.Healthy = false;
        using var failed = await api.GetPathAsync("/health/ready");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, failed.StatusCode);
        var result = await TestApi.ReadAsync(failed);
        Assert.Equal("unavailable", result["status"]?.GetValue<string>());
        Assert.DoesNotContain("private-health-detail", result.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AFailingDependencyStopsStartupBeforeTheServerListens()
    {
        var port = FreePort();
        await using var app = Application.Configure().CreateWeb(["--Logging:LogLevel:Default=None"], Widgets.Setup(services: services =>
            services.AddHealthChecks().AddCheck("database", new SwitchCheck(healthy: false))));
        app.Urls.Add("http://127.0.0.1:" + port);
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => app.StartAsync(TestApi.Cancellation));
        Assert.Contains("database", failure.Message, StringComparison.Ordinal);
        using var client = new TcpClient();
        await Assert.ThrowsAnyAsync<SocketException>(() => client.ConnectAsync(IPAddress.Loopback, port, TestApi.Cancellation).AsTask());
    }

    [Fact]
    public async Task ARouteWithAnUnknownLimiterStopsStartup()
    {
        await using var app = Application.Configure().CreateWeb(["--Logging:LogLevel:Default=None"], new ApplicationBuilderOptions
        {
            Services = TestRoutes.Controllers(typeof(UnknownLimiterController)),
        });
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() => app.StartAsync(TestApi.Cancellation));
        Assert.Contains("missing", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ABodyWithoutAValidatorStopsStartup()
    {
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
        {
            var app = Application.Configure().CreateWeb(["--Logging:LogLevel:Default=None"], new ApplicationBuilderOptions
            {
                Services = TestRoutes.Controllers(typeof(UnvalidatedController)),
            });
            await using (app.ConfigureAwait(false))
                await app.StartAsync(TestApi.Cancellation).ConfigureAwait(false);
        });
        Assert.Contains("without a registered validator", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RequestScopesAreDisposedAfterEachRequest()
    {
        await using var app = TestApi.Create();
        using var api = await app.StartClientAsync();
        var disposals = app.Service<Channel<ScopeProbe>>().Reader;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestApi.Cancellation);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        using var first = await api.GetPathAsync("/v1/test-scope");
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var firstScope = await disposals.ReadAsync(timeout.Token);
        using var second = await api.GetPathAsync("/v1/test-scope");
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.NotSame(firstScope, await disposals.ReadAsync(timeout.Token));
        Assert.False(disposals.TryRead(out _));
    }

    [Fact]
    public async Task ShutdownWaitsForRequestsInFlight()
    {
        await using var app = TestApi.Create();
        using var api = await app.StartClientAsync();
        var store = app.Service<WidgetStore>();
        Func<CancellationToken, Task> stop = app.StopAsync;
        var stopper = StopDuringRequestAsync(stop, store);
        using var response = await api.GetPathAsync("/v1/test-slow");
        Assert.True(await stopper.WaitAsync(TestApi.Cancellation));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task<bool> StopDuringRequestAsync(Func<CancellationToken, Task> stop, WidgetStore store)
    {
        await store.SlowStarted.Task.WaitAsync(TestApi.Cancellation).ConfigureAwait(false);
        var stopping = stop(TestApi.Cancellation);
        var waited = !stopping.IsCompleted;
        store.SlowGate.SetResult();
        await stopping.ConfigureAwait(false);
        return waited;
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }
}
