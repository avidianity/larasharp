using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Cache.Drivers;
using Larasharp.Framework.Support;
using Xunit;

namespace Larasharp.Tests.Unit.Cache;

public sealed class RememberSingleFlightTests : IDisposable
{
    private readonly Clock clock = CreateFrozenClock();
    private readonly ArrayCache backend;
    private readonly CacheStore store;

    public RememberSingleFlightTests()
    {
        backend = new ArrayCache(clock);
        store = new CacheStore(backend, "demo:production", clock.Now, clock);
    }

    public void Dispose() => backend.Dispose();

    [Fact]
    public async Task ColdKeyRunsFactoryOnceAcrossConcurrentCallersAndWarmKeyCostsOneRoundTrip()
    {
        var spy = new CountingCacheDriver(backend);
        var storeA = new CacheStore(spy, "demo:production", clock.Now, clock);
        var storeB = new CacheStore(spy, "demo:production", clock.Now, clock);
        var token = TestContext.Current.CancellationToken;

        var gate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;

        Task<string> Compute()
        {
            Interlocked.Increment(ref calls);
            started.TrySetResult();
            return gate.Task;
        }

        var first = storeA.RememberAsync("hot", TimeSpan.FromMinutes(1), Compute, token);
        await started.Task.WaitAsync(token);

        var others = Enumerable.Range(0, 9)
            .Select(index => (index % 2 == 0 ? storeA : storeB).RememberAsync("hot", TimeSpan.FromMinutes(1), Compute, token))
            .ToArray();

        gate.SetResult("computed-value");
        var results = await Task.WhenAll([first, .. others]);

        Assert.Equal(1, Volatile.Read(ref calls));
        Assert.All(results, value => Assert.Equal("computed-value", value));

        // Warm key costs exactly one get round trip and zero lock operations.
        spy.Reset();
        var warm = await storeA.RememberAsync("hot", TimeSpan.FromMinutes(1), Compute, token);
        Assert.Equal("computed-value", warm);
        Assert.Equal(1, spy.TotalCalls);
        Assert.Equal(1, spy.GetCalls);
        Assert.Equal(0, spy.LockCalls);
    }

    [Fact]
    public async Task WaiterFallsBackToDirectComputationAfterBoundedWait()
    {
        var token = TestContext.Current.CancellationToken;

        // Simulate a dead remote server holding the distributed lock without an in-process flight.
        var remoteOwner = await store.AcquireAsync("remember:stuck", TimeSpan.FromSeconds(30));
        Assert.NotNull(remoteOwner);

        var computed = 0;
        var waiter = store.RememberAsync("stuck", TimeSpan.FromMinutes(1), () =>
        {
            Interlocked.Increment(ref computed);
            return Task.FromResult("fallback-value");
        }, token);

        // Advance time step-by-step past the 5-second wait bound.
        for (var i = 0; i < 205 && !waiter.IsCompleted; i++)
        {
            clock.Advance(TimeSpan.FromMilliseconds(25));
            await Task.Yield();
        }

        Assert.Equal("fallback-value", await waiter.WaitAsync(token));
        Assert.Equal(1, Volatile.Read(ref computed));
        Assert.Equal("fallback-value", await store.GetAsync("stuck"));
    }

    [Fact]
    public async Task FactoryFailureReleasesLockDoesNotCacheAndLetsNextWaiterSucceed()
    {
        var token = TestContext.Current.CancellationToken;
        var (first, firstGate) = await StartBlockedAsync("flaky", TimeSpan.FromMinutes(1), token);

        var secondCalls = 0;
        var second = store.RememberAsync("flaky", TimeSpan.FromMinutes(1), () =>
        {
            Interlocked.Increment(ref secondCalls);
            return Task.FromResult("recovered");
        }, token);

        var boom = new InvalidOperationException("upstream failed");
        firstGate.SetException(boom);

        var thrown = await Assert.ThrowsAsync<InvalidOperationException>(() => first);
        Assert.Same(boom, thrown);
        Assert.Equal("recovered", await second.WaitAsync(token));
        Assert.Equal(1, Volatile.Read(ref secondCalls));
        Assert.Equal("recovered", await store.GetAsync("flaky"));
    }

    [Fact]
    public async Task CancellingWaiterOrComputingCallerDoesNotCancelOthers()
    {
        var token = TestContext.Current.CancellationToken;

        using var ownerCts = new CancellationTokenSource();
        using var waiterCts = new CancellationTokenSource();
        var (owner, gate) = await StartBlockedAsync("cancel-test", TimeSpan.FromMinutes(1), ownerCts.Token);

        var cancelledWaiter = store.RememberAsync("cancel-test", TimeSpan.FromMinutes(1), () => Task.FromResult("unused"), waiterCts.Token);
        var survivingWaiter = store.RememberAsync("cancel-test", TimeSpan.FromMinutes(1), () => Task.FromResult("unused"), token);

        await waiterCts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelledWaiter);

        await ownerCts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => owner);

        gate.SetResult("shared-answer");
        Assert.Equal("shared-answer", await survivingWaiter.WaitAsync(token));
        Assert.Equal("shared-answer", await store.GetAsync("cancel-test"));
    }

    [Fact]
    public async Task SlowFactoryExceedingLockTtlDoesNotReleaseAnotherOwnersLock()
    {
        var token = TestContext.Current.CancellationToken;
        var (slow, gate) = await StartBlockedAsync("slow-key", TimeSpan.FromMinutes(5), token);

        // Expire the 30-second lock and let another server acquire it.
        clock.Advance(TimeSpan.FromSeconds(31));
        var otherOwner = await store.AcquireAsync("remember:slow-key", TimeSpan.FromSeconds(30));
        Assert.NotNull(otherOwner);

        // Slow factory finishes and attempts to release its expired owner token.
        gate.SetResult("slow-result");
        Assert.Equal("slow-result", await slow.WaitAsync(token));

        // The other server's lock must still be intact.
        Assert.Null(await store.AcquireAsync("remember:slow-key", TimeSpan.FromSeconds(30)));
        Assert.True(await store.ReleaseAsync("remember:slow-key", otherOwner));
    }

    [Fact]
    public async Task SupportsNullDefaultNullDriverNestedKeysReentrantSameKeyAndScopes()
    {
        var token = TestContext.Current.CancellationToken;

        // Cached null and default values behave as before (factory runs once).
        var nullCalls = 0;
        Assert.Null(await store.RememberAsync<string?>("nullable", TimeSpan.FromMinutes(1), () =>
        {
            nullCalls++;
            return Task.FromResult<string?>(null);
        }, cancellationToken: token));
        Assert.Null(await store.RememberAsync<string?>("nullable", TimeSpan.FromMinutes(1), () =>
        {
            nullCalls++;
            return Task.FromResult<string?>("unexpected");
        }, cancellationToken: token));
        Assert.Equal(1, nullCalls);

        var zeroCalls = 0;
        Assert.Equal(0, await store.RememberAsync("zero", TimeSpan.FromMinutes(1), () =>
        {
            zeroCalls++;
            return Task.FromResult(0);
        }, cancellationToken: token));
        Assert.Equal(0, await store.RememberAsync("zero", TimeSpan.FromMinutes(1), () =>
        {
            zeroCalls++;
            return Task.FromResult(99);
        }, cancellationToken: token));
        Assert.Equal(1, zeroCalls);

        // NullCache computes directly without locking.
        var nullStore = new CacheStore(new NullCache(), "demo:local", clock.Now, clock);
        Assert.Equal("direct", await nullStore.RememberAsync("k", TimeSpan.FromMinutes(1), () => Task.FromResult("direct"), token));

        // Nested different keys and reentrant same key inside its own factory do not hang.
        var outer = await store.RememberAsync("outer", TimeSpan.FromMinutes(1), async () =>
        {
            var inner = await store.RememberAsync("inner", TimeSpan.FromMinutes(1), () => Task.FromResult("nested"), token).ConfigureAwait(true);
            var reentrant = await store.RememberAsync("outer", TimeSpan.FromMinutes(1), () => Task.FromResult("self"), token).ConfigureAwait(true);
            return $"{inner}:{reentrant}";
        }, token);
        Assert.Equal("nested:self", outer);

        // Distinct scopes do not block each other on the same key name.
        var scopeAGate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var scopeAStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var scopeA = store.Scoped("tenant-a").RememberAsync("shared-name", TimeSpan.FromMinutes(1), () =>
        {
            scopeAStarted.TrySetResult();
            return scopeAGate.Task;
        }, token);
        await scopeAStarted.Task.WaitAsync(token);

        var scopeBValue = await store.Scoped("tenant-b").RememberAsync("shared-name", TimeSpan.FromMinutes(1), () => Task.FromResult("from-b"), token);
        Assert.Equal("from-b", scopeBValue);

        scopeAGate.SetResult("from-a");
        Assert.Equal("from-a", await scopeA.WaitAsync(token));

        // In-process waiter times out after 5s and computes directly when owner stalls.
        var (stalledOwner, stalledGate) = await StartBlockedAsync("inproc-timeout", TimeSpan.FromMinutes(1), token);
        var timedOutWaiter = store.RememberAsync("inproc-timeout", TimeSpan.FromMinutes(1), () => Task.FromResult("inproc-fallback"), token);
        clock.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal("inproc-fallback", await timedOutWaiter.WaitAsync(token));
        stalledGate.SetResult("stalled-done");
        Assert.Equal("stalled-done", await stalledOwner.WaitAsync(token));

        // Lock release failure does not mask the computed value.
        var flakyRelease = new FailingReleaseCacheDriver(backend);
        var flakyStore = new CacheStore(flakyRelease, "demo:flaky", clock.Now, clock);
        Assert.Equal("still-returned", await flakyStore.RememberAsync("rel-key", TimeSpan.FromMinutes(1), () => Task.FromResult("still-returned"), token));
    }

    private sealed class FailingReleaseCacheDriver(ICacheDriver inner) : ICacheDriver
    {
        public Task<string?> ExecuteAsync(CacheOperation operation) =>
            operation.Verb == "release"
                ? Task.FromException<string?>(new IOException("release failed"))
                : inner.ExecuteAsync(operation);
    }

    private async Task<(Task<string> Call, TaskCompletionSource<string> Gate)> StartBlockedAsync(
        string key, TimeSpan ttl, CancellationToken cancellationToken)
    {
        var gate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var call = store.RememberAsync(key, ttl, () =>
        {
            started.TrySetResult();
            return gate.Task;
        }, cancellationToken);
        await started.Task.WaitAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);
        return (call, gate);
    }

    private static Clock CreateFrozenClock()
    {
        var clock = new Clock();
        clock.Freeze(new DateTimeOffset(2031, 6, 1, 0, 0, 0, TimeSpan.Zero));
        return clock;
    }

    private sealed class CountingCacheDriver(ICacheDriver inner) : ICacheDriver
    {
        private int totalCalls;
        private int getCalls;
        private int lockCalls;

        public int TotalCalls => Volatile.Read(ref totalCalls);
        public int GetCalls => Volatile.Read(ref getCalls);
        public int LockCalls => Volatile.Read(ref lockCalls);

        public void Reset()
        {
            Interlocked.Exchange(ref totalCalls, 0);
            Interlocked.Exchange(ref getCalls, 0);
            Interlocked.Exchange(ref lockCalls, 0);
        }

        public Task<string?> ExecuteAsync(CacheOperation operation)
        {
            Interlocked.Increment(ref totalCalls);
            if (operation.Scope.StartsWith("locks:", StringComparison.Ordinal))
                Interlocked.Increment(ref lockCalls);
            else if (operation.Verb == "get")
                Interlocked.Increment(ref getCalls);
            return inner.ExecuteAsync(operation);
        }
    }
}
