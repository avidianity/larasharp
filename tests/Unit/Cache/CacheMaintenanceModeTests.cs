using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Cache.Drivers;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Configuration.Contracts;
using Larasharp.Framework.Http.Middleware;
using Larasharp.Framework.Support;
using Larasharp.Tests.Support.Bootstrap;
using Larasharp.Tests.Support.Http;
using System.Net;
using Xunit;

namespace Larasharp.Tests.Unit.Cache;

public sealed class CacheMaintenanceModeTests
{
    [Fact]
    public async Task ActivateAndDeactivatePropagateAcrossServersAndSurviveClear()
    {
        var clock = new Clock();
        clock.Freeze(new DateTimeOffset(2031, 6, 1, 0, 0, 0, TimeSpan.Zero));
        using var backend = new ArrayCache(clock);
        var appCache = new CacheStore(backend, "demo:production", clock.Now);
        var serverA = new CacheMaintenanceMode(backend, "demo:production", clock.Now, clock);
        var serverB = new CacheMaintenanceMode(backend, "demo:production", clock.Now, clock);
        var token = TestContext.Current.CancellationToken;

        Assert.False(await serverA.IsActiveAsync(token));
        Assert.False(await serverB.IsActiveAsync(token));

        var payload = new MaintenancePayload(
            Status: StatusCodes.Status503ServiceUnavailable,
            RetryAfterSeconds: 45,
            Secret: "ops-bypass",
            Except: ["/health"],
            Message: "Deploying.");
        await serverA.ActivateAsync(payload, token);

        Assert.True(await serverA.IsActiveAsync(token));
        Assert.False(await serverB.IsActiveAsync(token));

        clock.Advance(TimeSpan.FromSeconds(1));
        var observed = await serverB.CurrentAsync(token);
        Assert.NotNull(observed);
        Assert.Equal(45, observed.RetryAfterSeconds);
        Assert.Equal("Deploying.", observed.Message);
        Assert.True(observed.MatchesSecret("ops-bypass"));
        Assert.True(observed.IsExcluded("/health"));

        await appCache.PutAsync("greeting", "hello", TimeSpan.FromMinutes(5));
        await appCache.ClearAsync();
        await appCache.Scoped("maintenance").ClearAsync();
        Assert.Null(await appCache.GetAsync("greeting"));

        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.True(await serverB.IsActiveAsync(token));

        await serverA.DeactivateAsync(token);
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.False(await serverB.IsActiveAsync(token));
    }

    [Fact]
    public async Task CachesStateForOneSecondAndSharesConcurrentRefresh()
    {
        var clock = CreateFrozenClock();
        using var inner = new ArrayCache(clock);
        var driver = new ControlledCacheDriver(inner);
        var mode = new CacheMaintenanceMode(driver, "demo:production", clock.Now, clock);
        var token = TestContext.Current.CancellationToken;

        await mode.ActivateAsync(new MaintenancePayload(Message: "Down"), token);
        driver.ResetGets();

        // Within 1 second after activation, reads come from process memory with zero cache calls.
        for (var i = 0; i < 5; i++)
            Assert.Equal("Down", (await mode.CurrentAsync(token))!.Message);
        Assert.Equal(0, driver.GetCalls);

        // Advance 1 second: 10 concurrent callers share a single cache refresh.
        clock.Advance(TimeSpan.FromSeconds(1));
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        driver.BlockNextGet(gate.Task);

        using var cancelledCaller = new CancellationTokenSource();
        var cancelledTask = mode.CurrentAsync(cancelledCaller.Token).AsTask();
        var waiters = Enumerable.Range(0, 9).Select(_ => mode.CurrentAsync(token).AsTask()).ToArray();

        await driver.WaitForGetStartedAsync(token);
        Assert.Equal(1, driver.GetCalls);

        await cancelledCaller.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelledTask);

        gate.SetResult();
        var results = await Task.WhenAll(waiters);
        Assert.All(results, item => Assert.Equal("Down", item?.Message));
        Assert.Equal(1, driver.GetCalls);
    }

    [Fact]
    public async Task OutageFailsOpenWithoutKnownStateAndKeepsLastKnownStateAfterwards()
    {
        var clock = new Clock();
        clock.Freeze(new DateTimeOffset(2031, 6, 1, 0, 0, 0, TimeSpan.Zero));
        using var inner = new ArrayCache(clock);
        var driver = new ControlledCacheDriver(inner) { FailGets = true };
        var mode = new CacheMaintenanceMode(driver, "demo:production", clock.Now, clock);
        var token = TestContext.Current.CancellationToken;

        // No known state yet + cache unreachable -> fail open (live), do not crash.
        Assert.Null(await mode.CurrentAsync(token));
        Assert.False(await mode.IsActiveAsync(token));
        Assert.Equal(1, driver.GetCalls);

        // Cache recovers and maintenance is active.
        driver.FailGets = false;
        var writer = new CacheMaintenanceMode(inner, "demo:production", clock.Now, clock);
        await writer.ActivateAsync(new MaintenancePayload(Status: 503, RetryAfterSeconds: 30, Message: "Upgrading"), token);
        clock.Advance(TimeSpan.FromSeconds(1));
        var active = await mode.CurrentAsync(token);
        Assert.NotNull(active);
        Assert.Equal("Upgrading", active.Message);

        // Cache goes down while maintenance is active -> must keep active maintenance state.
        driver.FailGets = true;
        clock.Advance(TimeSpan.FromSeconds(1));
        var duringOutage = await mode.CurrentAsync(token);
        Assert.NotNull(duringOutage);
        Assert.Equal("Upgrading", duringOutage.Message);

        // Cache recovers after `up` -> returns to live.
        driver.FailGets = false;
        await writer.DeactivateAsync(token);
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Null(await mode.CurrentAsync(token));
    }

    [Fact]
    public async Task HttpMiddlewareHonorsSecretBypassRetryAndExclusionsWithCacheDriver()
    {
        var clock = CreateFrozenClock();
        using var backend = new ArrayCache(clock);
        var mode = new CacheMaintenanceMode(backend, "demo:production", clock.Now, clock);
        var token = TestContext.Current.CancellationToken;

        var setup = new ApplicationBuilderOptions
        {
            Services = services =>
            {
                TestRoutes.Controllers(typeof(HealthController))(services);
                services.AddSingleton<IMaintenanceMode>(mode);
            },
        };
        await using var app = TestApi.Create(setup);
        using var client = await app.StartClientAsync();

        await mode.ActivateAsync(new MaintenancePayload(
            Status: StatusCodes.Status503ServiceUnavailable,
            RetryAfterSeconds: 90,
            Secret: "cache-secret-123",
            Except: ["/excluded"],
            Message: "Cache maintenance."), token);

        using var blocked = await client.GetPathAsync("/health");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, blocked.StatusCode);
        Assert.Equal("90", blocked.Headers.GetValues("Retry-After").Single());

        using var excluded = await client.GetPathAsync("/excluded");
        Assert.Equal(HttpStatusCode.NotFound, excluded.StatusCode);

        using var bypassReq = new HttpRequestMessage(HttpMethod.Get, "/health");
        bypassReq.Headers.Add(MaintenanceModeMiddleware.SecretHeader, "cache-secret-123");
        using var bypassRes = await client.SendAsync(bypassReq, token);
        Assert.Equal(HttpStatusCode.OK, bypassRes.StatusCode);
    }

    [Fact]
    public void DelegatesSingleServerMarkerAndValidatesConfig()
    {
        using var array = new ArrayCache();
        var single = new CacheMaintenanceMode(array, "demo:local", () => DateTimeOffset.UnixEpoch);
        Assert.True(single.IsSingleServerOnly);
        Assert.Contains("ArrayCache", single.SingleServerReason, StringComparison.Ordinal);
        Assert.NotEmpty(single.SingleServerFix);

        var shared = new CacheMaintenanceMode(new SharedStubCache(), "demo:production", () => DateTimeOffset.UnixEpoch);
        Assert.False(shared.IsSingleServerOnly);
        Assert.Empty(shared.SingleServerReason);
        Assert.Empty(shared.SingleServerFix);

        var temp = RuntimeProcess.CreateWorkspace("maint-cfg ");
        try
        {
            TestEnvFile.Write(temp.FullName, new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["MAINTENANCE_DRIVER"] = "cache",
            });
            var envPath = Path.Combine(temp.FullName, ".env");
            var options = ApplicationOptions.Load(envPath);
            Assert.Equal("cache", options.App.MaintenanceDriver);
            Assert.Throws<InvalidDataException>(() => ApplicationOptions.Load(envPath, new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["MAINTENANCE_DRIVER"] = "invalid",
            }));
        }
        finally
        {
            temp.Delete(true);
        }
    }

    private static Clock CreateFrozenClock()
    {
        var clock = new Clock();
        clock.Freeze(new DateTimeOffset(2031, 6, 1, 0, 0, 0, TimeSpan.Zero));
        return clock;
    }

    private sealed class SharedStubCache : ICacheDriver
    {
        public Task<string?> ExecuteAsync(CacheOperation operation) => Task.FromResult<string?>(null);
    }

    private sealed class ControlledCacheDriver(ICacheDriver inner) : ICacheDriver
    {
        private int getCalls;
        private Task? nextGetGate;
        private TaskCompletionSource? getStarted;

        public bool FailGets { get; set; }
        public int GetCalls => Volatile.Read(ref getCalls);

        public void ResetGets() => Interlocked.Exchange(ref getCalls, 0);

        public void BlockNextGet(Task gate)
        {
            nextGetGate = gate;
            getStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        public Task WaitForGetStartedAsync(CancellationToken cancellationToken) =>
            getStarted!.Task.WaitAsync(cancellationToken);

        public async Task<string?> ExecuteAsync(CacheOperation operation)
        {
            if (operation.Verb == "get")
            {
                Interlocked.Increment(ref getCalls);
                var gate = Interlocked.Exchange(ref nextGetGate, null);
                if (gate is not null)
                {
                    getStarted?.TrySetResult();
                    await gate.ConfigureAwait(false);
                }
                if (FailGets)
                    throw new IOException("Cache unreachable.");
            }
            return await inner.ExecuteAsync(operation).ConfigureAwait(false);
        }
    }
}
