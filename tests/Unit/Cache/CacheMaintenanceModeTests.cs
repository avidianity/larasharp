using Larasharp.Framework.Foundation.Contracts;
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

        await appCache.PutAsync("greeting", "hello", TimeSpan.FromMinutes(5), TestContext.Current.CancellationToken);
        await appCache.ClearAsync(TestContext.Current.CancellationToken);
        await appCache.Scoped("maintenance").ClearAsync(TestContext.Current.CancellationToken);
        Assert.Null(await appCache.GetAsync("greeting", TestContext.Current.CancellationToken));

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
    public async Task ReadOfAStoreThatNeverAnswersEndsWithItsToken()
    {
        var clock = CreateFrozenClock();
        using var inner = new ArrayCache(clock);
        var driver = new ControlledCacheDriver(inner);
        var mode = new CacheMaintenanceMode(driver, "demo:production", clock.Now, clock);
        var token = TestContext.Current.CancellationToken;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(token);
        driver.BlockNextGet(new TaskCompletionSource().Task);

        var read = mode.ReadAsync(cancellation.Token);
        await driver.WaitForGetStartedAsync(token);
        Assert.False(read.IsCompleted);
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => read.WaitAsync(TimeSpan.FromSeconds(5), token));
    }

    [Fact]
    public async Task StalledCacheBoundsStarterWaitAndServesKnownStateImmediatelyToOtherRequests()
    {
        var clock = CreateFrozenClock();
        using var inner = new ArrayCache(clock);
        var driver = new ControlledCacheDriver(inner);
        var mode = new CacheMaintenanceMode(driver, "demo:production", clock.Now, clock);
        var token = TestContext.Current.CancellationToken;

        // Unknown state: waits at most 1 second then serves live (null).
        var initialGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        driver.BlockNextGet(initialGate.Task);
        var initialCall = mode.CurrentAsync(token).AsTask();
        await driver.WaitForGetStartedAsync(token);
        clock.Advance(TimeSpan.FromMilliseconds(999));
        await Task.Yield();
        Assert.False(initialCall.IsCompleted);
        clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Null(await initialCall.WaitAsync(TimeSpan.FromSeconds(5), token));
        initialGate.SetResult();
        await Task.Yield();

        // Known state: starter waits up to 250ms; other requests serve known state immediately.
        await mode.ActivateAsync(new MaintenancePayload(Message: "KnownDown"), token);
        driver.ResetGets();
        clock.Advance(TimeSpan.FromSeconds(1));

        var stalledGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        driver.BlockNextGet(stalledGate.Task);

        var starter = mode.CurrentAsync(token).AsTask();
        await driver.WaitForGetStartedAsync(token);
        Assert.False(starter.IsCompleted);

        // Concurrent request serves known state at once without waiting.
        var concurrent = mode.CurrentAsync(token);
        Assert.True(concurrent.IsCompletedSuccessfully);
        Assert.Equal("KnownDown", (await concurrent.ConfigureAwait(true))?.Message);
        Assert.Equal(1, driver.GetCalls);

        // Starter still waits until 250ms, then serves known state while refresh continues.
        clock.Advance(TimeSpan.FromMilliseconds(249));
        await Task.Yield();
        Assert.False(starter.IsCompleted);
        clock.Advance(TimeSpan.FromMilliseconds(1));
        Assert.Equal("KnownDown", (await starter.WaitAsync(TimeSpan.FromSeconds(5), token))?.Message);

        // Subsequent request while refresh is still in flight serves known state immediately with no second refresh.
        var afterTimeout = mode.CurrentAsync(token);
        Assert.True(afterTimeout.IsCompletedSuccessfully);
        Assert.Equal("KnownDown", (await afterTimeout.ConfigureAwait(true))?.Message);
        Assert.Equal(1, driver.GetCalls);

        stalledGate.SetResult();
    }

    [Fact]
    public async Task RefreshStartedBeforeDownOrUpDoesNotOverwriteNewerState()
    {
        var clock = CreateFrozenClock();
        using var inner = new ArrayCache(clock);
        var driver = new ControlledCacheDriver(inner);
        var mode = new CacheMaintenanceMode(driver, "demo:production", clock.Now, clock);
        var token = TestContext.Current.CancellationToken;

        // Observe initial live state.
        Assert.Null(await mode.CurrentAsync(token));
        clock.Advance(TimeSpan.FromSeconds(1));

        // Start a refresh that reads null (before down), then pause before returning.
        var beforeDownGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        driver.BlockNextGetAfterRead(beforeDownGate.Task);
        var staleRefresh = mode.CurrentAsync(token).AsTask();
        await driver.WaitForGetStartedAsync(token);

        // Activate maintenance while the stale refresh is still in flight.
        await mode.ActivateAsync(new MaintenancePayload(Message: "FreshDown"), token);
        beforeDownGate.SetResult();
        await staleRefresh.WaitAsync(token);

        // Stale refresh must NOT overwrite FreshDown with null.
        Assert.Equal("FreshDown", (await mode.CurrentAsync(token))?.Message);

        // Now test the reverse: refresh reads FreshDown, then DeactivateAsync runs before it completes.
        clock.Advance(TimeSpan.FromSeconds(1));
        var beforeUpGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        driver.BlockNextGetAfterRead(beforeUpGate.Task);
        var staleDownRefresh = mode.CurrentAsync(token).AsTask();
        await driver.WaitForGetStartedAsync(token);

        await mode.DeactivateAsync(token);
        beforeUpGate.SetResult();
        await staleDownRefresh.WaitAsync(token);

        // Stale refresh must NOT overwrite live (null) with FreshDown.
        Assert.Null(await mode.CurrentAsync(token));
    }

    [Fact]
    public async Task OutageLogsSingleWarningAndSingleRecoveryInformation()
    {
        var clock = CreateFrozenClock();
        using var inner = new ArrayCache(clock);
        var driver = new ControlledCacheDriver(inner) { FailGets = true };
        var logger = new RecordingLogger();
        var mode = new CacheMaintenanceMode(driver, "demo:production", clock.Now, clock, logger: logger);
        var token = TestContext.Current.CancellationToken;

        // Multiple failed refreshes with no known state log only one warning stating "live".
        Assert.Null(await mode.CurrentAsync(token));
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Null(await mode.CurrentAsync(token));
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Null(await mode.CurrentAsync(token));

        var initialWarnings = logger.Entries.Where(entry => entry.Level == LogLevel.Warning).ToArray();
        Assert.Single(initialWarnings);
        Assert.Contains("live", initialWarnings[0].Message, StringComparison.Ordinal);

        // Recovery logs one information entry.
        driver.FailGets = false;
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Null(await mode.CurrentAsync(token));
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Null(await mode.CurrentAsync(token));

        var recoveries = logger.Entries.Where(entry => entry.Level == LogLevel.Information).ToArray();
        Assert.Single(recoveries);

        // Outage after a known state logs one warning stating "last known state".
        driver.FailGets = true;
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Null(await mode.CurrentAsync(token));
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Null(await mode.CurrentAsync(token));

        var allWarnings = logger.Entries.Where(entry => entry.Level == LogLevel.Warning).ToArray();
        Assert.Equal(2, allWarnings.Length);
        Assert.Contains("last known state", allWarnings[1].Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task HungRefreshTimesOutAfterFiveSecondsLogsWarningAndNextRefreshSeesNewState()
    {
        var clock = CreateFrozenClock();
        using var inner = new ArrayCache(clock);
        var driver = new ControlledCacheDriver(inner);
        var logger = new RecordingLogger();
        var mode = new CacheMaintenanceMode(driver, "demo:production", clock.Now, clock, logger: logger);
        var writer = new CacheMaintenanceMode(inner, "demo:production", clock.Now, clock);
        var token = TestContext.Current.CancellationToken;

        // Observe initial live state, then activate maintenance on another server.
        Assert.Null(await mode.CurrentAsync(token));
        await writer.ActivateAsync(new MaintenancePayload(Message: "RecoveredDown"), token);

        // Next refresh hangs forever (driver never completes).
        clock.Advance(TimeSpan.FromSeconds(1));
        var neverCompletes = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        driver.BlockNextGet(neverCompletes.Task);

        var hungStarter = mode.CurrentAsync(token).AsTask();
        await driver.WaitForGetStartedAsync(token);

        // Starter returns known state at 250 ms while refresh continues.
        clock.Advance(TimeSpan.FromMilliseconds(250));
        Assert.Null(await hungStarter.WaitAsync(TimeSpan.FromSeconds(5), token));

        // Advance to 5 seconds total: the hung driver call times out and logs a warning.
        clock.Advance(TimeSpan.FromMilliseconds(4750));
        await Task.Yield();
        Assert.Contains(logger.Entries, entry => entry.Level == LogLevel.Warning);

        // Next refresh after the 1-second interval runs fresh and observes the new state.
        clock.Advance(TimeSpan.FromSeconds(1));
        var observed = await mode.CurrentAsync(token).AsTask().WaitAsync(TimeSpan.FromSeconds(5), token);
        Assert.Equal("RecoveredDown", observed?.Message);
        Assert.Contains(logger.Entries, entry => entry.Level == LogLevel.Information);

        // A late exception on the abandoned call must not become an unobserved task exception.
        neverCompletes.SetException(new IOException("late failure"));
    }

    [Fact]
    public async Task StaleKnownStateAfterIdleJoinsRefreshWithin250msAndSkipsWaitAfterwards()
    {
        var clock = CreateFrozenClock();
        using var inner = new ArrayCache(clock);
        var driver = new ControlledCacheDriver(inner);
        var mode = new CacheMaintenanceMode(driver, "demo:production", clock.Now, clock);
        var writer = new CacheMaintenanceMode(inner, "demo:production", clock.Now, clock);
        var token = TestContext.Current.CancellationToken;

        // Observe live state, then go idle for 8 seconds while another server activates maintenance.
        Assert.Null(await mode.CurrentAsync(token));
        await writer.ActivateAsync(new MaintenancePayload(Message: "IdleDown"), token);
        clock.Advance(TimeSpan.FromSeconds(8));

        var refreshGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        driver.BlockNextGet(refreshGate.Task);

        // 50 simultaneous requests arrive after idle time: all 50 join the refresh and see "IdleDown".
        var requests = Enumerable.Range(0, 50).Select(_ => mode.CurrentAsync(token).AsTask()).ToArray();
        await driver.WaitForGetStartedAsync(token);
        refreshGate.SetResult();

        var results = await Task.WhenAll(requests).WaitAsync(TimeSpan.FromSeconds(5), token);
        Assert.All(results, payload => Assert.Equal("IdleDown", payload?.Message));

        // Now idle 8 seconds again and stall the refresh past 250 ms.
        clock.Advance(TimeSpan.FromSeconds(8));
        var stallGate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        driver.BlockNextGet(stallGate.Task);

        var starter = mode.CurrentAsync(token).AsTask();
        await driver.WaitForGetStartedAsync(token);

        // Advance 250 ms: starter returns known state; a request arriving after 250 ms does not wait.
        clock.Advance(TimeSpan.FromMilliseconds(250));
        Assert.Equal("IdleDown", (await starter.WaitAsync(TimeSpan.FromSeconds(5), token))?.Message);

        var lateRequest = mode.CurrentAsync(token);
        Assert.True(lateRequest.IsCompletedSuccessfully);
        Assert.Equal("IdleDown", (await lateRequest.ConfigureAwait(true))?.Message);

        stallGate.SetResult();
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
            var options = SettingsStore.Load(envPath);
            Assert.Equal("cache", options.Get<AppOptions>().MaintenanceDriver);
            using var provider = new ServiceCollection().BuildServiceProvider();
            Assert.Throws<InvalidDataException>(() => SettingsStore.Load(envPath, new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["MAINTENANCE_DRIVER"] = "invalid",
            }).Get<AppOptions>().Check(provider));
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
        public StoreReach Reach => StoreReach.Everywhere;
        public Task<CacheEntry?> ExecuteAsync(CacheOperation operation, CancellationToken cancellationToken = default) => Task.FromResult<CacheEntry?>(null);
    }

    private sealed class RecordingLogger : ILogger
    {
        public List<(LogLevel Level, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter) =>
            Entries.Add((logLevel, formatter(state, exception)));
    }

    private sealed class ControlledCacheDriver(ICacheDriver inner) : ICacheDriver
    {
        public StoreReach Reach => inner.Reach;
        private int getCalls;
        private Task? nextGetGate;
        private Task? nextGetAfterReadGate;
        private TaskCompletionSource? getStarted;

        public bool FailGets { get; set; }
        public int GetCalls => Volatile.Read(ref getCalls);

        public void ResetGets() => Interlocked.Exchange(ref getCalls, 0);

        public void BlockNextGet(Task gate)
        {
            nextGetGate = gate;
            getStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        public void BlockNextGetAfterRead(Task gate)
        {
            nextGetAfterReadGate = gate;
            getStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        public Task WaitForGetStartedAsync(CancellationToken cancellationToken) =>
            getStarted!.Task.WaitAsync(cancellationToken);

        public async Task<CacheEntry?> ExecuteAsync(CacheOperation operation, CancellationToken cancellationToken = default)
        {
            if (operation.Verb == CacheVerb.Get)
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
                var afterGate = Interlocked.Exchange(ref nextGetAfterReadGate, null);
                if (afterGate is not null)
                {
                    var value = await inner.ExecuteAsync(operation, cancellationToken).ConfigureAwait(false);
                    getStarted?.TrySetResult();
                    await afterGate.ConfigureAwait(false);
                    return value;
                }
            }
            return await inner.ExecuteAsync(operation, cancellationToken).ConfigureAwait(false);
        }
    }
}
