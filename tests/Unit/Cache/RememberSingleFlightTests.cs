using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Cache.Drivers;
using Larasharp.Framework.Support;
using System.Diagnostics;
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
    public async Task CallerReReadsCacheAfterAcquiringLockEvenWithoutWaiting()
    {
        var token = TestContext.Current.CancellationToken;
        var aMissed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var allowALock = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gatedForA = new GatedFirstLockDriver(backend, aMissed, allowALock.Task);
        var storeA = new CacheStore(gatedForA, "demo:production", clock.Now, clock);
        var storeB = new CacheStore(backend, "demo:production", clock.Now, clock);

        var calls = 0;
        var callA = storeA.RememberAsync("race-key", TimeSpan.FromMinutes(1), () =>
        {
            Interlocked.Increment(ref calls);
            return Task.FromResult("from-a");
        }, token);

        await aMissed.Task.WaitAsync(token);

        var valueB = await storeB.RememberAsync("race-key", TimeSpan.FromMinutes(1), () =>
        {
            Interlocked.Increment(ref calls);
            return Task.FromResult("from-b");
        }, token);

        allowALock.SetResult();
        var valueA = await callA.WaitAsync(token);

        Assert.Equal("from-b", valueB);
        Assert.Equal("from-b", valueA);
        Assert.Equal(1, Volatile.Read(ref calls));
    }

    [Fact]
    public async Task WaiterFallsBackToDirectComputationAfterBoundedWait()
    {
        var token = TestContext.Current.CancellationToken;
        var remoteSpy = new CountingCacheDriver(backend);
        var remoteStore = new CacheStore(remoteSpy, "demo:production", clock.Now, clock);
        // Simulate a stalled remote server holding the remember lock in another process.
        var (remoteCall, remoteGate) = await StartBlockedAsync(remoteStore, "stuck", TimeSpan.FromMinutes(1), token);

        var localSpy = new CountingCacheDriver(backend);
        var localStore = new CacheStore(localSpy, "demo:production", clock.Now, clock);
        var computed = 0;
        var waiter = localStore.RememberAsync("stuck", TimeSpan.FromMinutes(1), () =>
        {
            Interlocked.Increment(ref computed);
            return Task.FromResult("fallback-value");
        }, token);

        // Advance frozen time until the waiter finishes, with a clear real-time deadline.
        var deadline = Stopwatch.StartNew();
        while (!waiter.IsCompleted)
        {
            if (deadline.Elapsed > TimeSpan.FromSeconds(10))
                Assert.Fail("Waiter did not fall back to direct computation after advancing past the 5-second bound.");
            clock.Advance(TimeSpan.FromMilliseconds(25));
            await Task.Yield();
        }

        Assert.Equal("fallback-value", await waiter.WaitAsync(token));
        Assert.Equal(1, Volatile.Read(ref computed));
        Assert.Equal("fallback-value", await localStore.GetAsync("stuck", TestContext.Current.CancellationToken));
        // Exponential backoff (25ms -> 250ms with jitter) makes far fewer polls than fixed 25ms (~200).
        Assert.InRange(localSpy.LockCalls, 5, 80);

        remoteGate.SetResult("remote-late");
        await remoteCall.WaitAsync(token);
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
        Assert.Equal("recovered", await store.GetAsync("flaky", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task CancellingWaiterDoesNotCancelComputingCallerOrOtherWaiters()
    {
        var token = TestContext.Current.CancellationToken;
        using var waiterCts = new CancellationTokenSource();
        var (owner, gate) = await StartBlockedAsync("cancel-waiter", TimeSpan.FromMinutes(1), token);

        var cancelledWaiter = store.RememberAsync("cancel-waiter", TimeSpan.FromMinutes(1), () => Task.FromResult("unused"), waiterCts.Token);
        var survivingWaiter = store.RememberAsync("cancel-waiter", TimeSpan.FromMinutes(1), () => Task.FromResult("unused"), token);

        await waiterCts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelledWaiter);

        gate.SetResult("shared-answer");
        Assert.Equal("shared-answer", await owner.WaitAsync(token));
        Assert.Equal("shared-answer", await survivingWaiter.WaitAsync(token));
        Assert.Equal("shared-answer", await store.GetAsync("cancel-waiter", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ComputingCallerAwaitsItsFactoryToCompletionEvenWhenCancelled()
    {
        var token = TestContext.Current.CancellationToken;
        using var ownerCts = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var scopedResourceDisposed = false;
        var factorySawDisposedResource = false;

        async Task<string> RunWithScopedResourceAsync()
        {
            try
            {
                return await store.RememberAsync("scoped-tx", TimeSpan.FromMinutes(1), async () =>
                {
                    started.TrySetResult();
                    var value = await gate.Task.ConfigureAwait(false);
                    factorySawDisposedResource = Volatile.Read(ref scopedResourceDisposed);
                    return value;
                }, ownerCts.Token).ConfigureAwait(false);
            }
            finally
            {
                Volatile.Write(ref scopedResourceDisposed, true);
            }
        }

        var owner = RunWithScopedResourceAsync();
        await started.Task.WaitAsync(token);
        await ownerCts.CancelAsync();
        await Task.Yield();

        Assert.False(owner.IsCompleted);
        Assert.False(Volatile.Read(ref scopedResourceDisposed));

        gate.SetResult("committed");
        Assert.Equal("committed", await owner.WaitAsync(token));
        Assert.False(factorySawDisposedResource);
    }

    [Fact]
    public async Task CancellingComputingCallerWithCancellableFactoryLetsWaiterCompute()
    {
        var token = TestContext.Current.CancellationToken;
        using var ownerCts = new CancellationTokenSource();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var factoryCancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var owner = store.RememberAsync("cancel-owner", TimeSpan.FromMinutes(1), async ct =>
        {
            started.TrySetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, ct).ConfigureAwait(false);
                return "never";
            }
            catch (OperationCanceledException)
            {
                factoryCancelled.TrySetResult();
                throw;
            }
        }, ownerCts.Token);
        await started.Task.WaitAsync(token);

        var waiterCalls = 0;
        var waiter = store.RememberAsync("cancel-owner", TimeSpan.FromMinutes(1), ct =>
        {
            Interlocked.Increment(ref waiterCalls);
            return Task.FromResult("computed-by-waiter");
        }, token);

        await ownerCts.CancelAsync();
        await factoryCancelled.Task.WaitAsync(token);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => owner);

        Assert.Equal("computed-by-waiter", await waiter.WaitAsync(token));
        Assert.Equal(1, Volatile.Read(ref waiterCalls));
        Assert.Equal("computed-by-waiter", await store.GetAsync("cancel-owner", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task UserLockWithRememberPrefixDoesNotBlockRememberAsyncAndClearKeepsLocks()
    {
        var token = TestContext.Current.CancellationToken;
        var userHandle = await store.Lock("remember:user-key", TimeSpan.FromMinutes(1)).AcquireAsync(TestContext.Current.CancellationToken);
        Assert.NotNull(userHandle);
        await using (userHandle.ConfigureAwait(true))
        {
            var (blocked, gate) = await StartBlockedAsync("user-key", TimeSpan.FromMinutes(1), token)
                .WaitAsync(TimeSpan.FromSeconds(5), token);
            await store.ClearAsync(TestContext.Current.CancellationToken);

            // Neither the user lock nor the internal remember lock was removed by ClearAsync.
            Assert.Null(await store.Lock("remember:user-key", TimeSpan.FromMinutes(1)).AcquireAsync(TestContext.Current.CancellationToken));

            gate.SetResult("unblocked");
            Assert.Equal("unblocked", await blocked.WaitAsync(TimeSpan.FromSeconds(5), token));
        }
    }

    [Fact]
    public async Task BackgroundWorkStartedInsideFactoryDoesNotBypassSingleFlightAfterFactoryFinishes()
    {
        var token = TestContext.Current.CancellationToken;
        var afterFactory = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var innerGate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var innerStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var laterCalls = 0;
        Task<string[]>? backgroundBatch = null;

        await store.RememberAsync("bg-key", TimeSpan.FromMinutes(1), () =>
        {
            backgroundBatch = Task.Run(async () =>
            {
                await afterFactory.Task.ConfigureAwait(false);
                var tasks = Enumerable.Range(0, 20).Select(_ => store.RememberAsync("bg-key", TimeSpan.FromMinutes(1), () =>
                {
                    Interlocked.Increment(ref laterCalls);
                    innerStarted.TrySetResult();
                    return innerGate.Task;
                }, token)).ToArray();
                return await Task.WhenAll(tasks).ConfigureAwait(false);
            }, token);
            return Task.FromResult("initial");
        }, token);

        Assert.True(await store.ForgetAsync("bg-key", TestContext.Current.CancellationToken));
        afterFactory.SetResult();
        await innerStarted.Task.WaitAsync(token);
        // Frozen time never ends a retry delay, so every other caller must be waiting for the computation before it finishes.
        await WaitForPendingTimersAsync(19, token);
        innerGate.SetResult("recomputed");

        var results = await backgroundBatch!.WaitAsync(TimeSpan.FromSeconds(10), token);
        Assert.Equal(1, Volatile.Read(ref laterCalls));
        Assert.All(results, value => Assert.Equal("recomputed", value));
    }

    [Fact]
    public async Task SlowFactoryExceedingLockTtlDoesNotReleaseAnotherOwnersLock()
    {
        var token = TestContext.Current.CancellationToken;
        var serverA = new CacheStore(new CountingCacheDriver(backend), "demo:production", clock.Now, clock);
        var serverB = new CacheStore(new CountingCacheDriver(backend), "demo:production", clock.Now, clock);

        var (slowA, gateA) = await StartBlockedAsync(serverA, "slow-key", TimeSpan.FromMinutes(5), token);

        // Expire the 30-second lock and let server B acquire the internal remember lock.
        clock.Advance(TimeSpan.FromSeconds(31));
        var (ownerB, gateB) = await StartBlockedAsync(serverB, "slow-key", TimeSpan.FromMinutes(5), token);

        // Server A finishes and tries to release its expired owner token; clear the value A wrote so server C tests the lock.
        gateA.SetResult("slow-result");
        Assert.Equal("slow-result", await slowA.WaitAsync(token));
        Assert.True(await serverA.ForgetAsync("slow-key", TestContext.Current.CancellationToken));

        // Server B's lock must still be intact, so server C cannot immediately enter its factory.
        var serverC = new CacheStore(new CountingCacheDriver(backend), "demo:production", clock.Now, clock);
        var serverCEntered = false;
        var callC = serverC.RememberAsync("slow-key", TimeSpan.FromMinutes(5), () =>
        {
            serverCEntered = true;
            return Task.FromResult("from-c");
        }, token);
        await Task.Yield();
        Assert.False(serverCEntered);

        gateB.SetResult("from-b");
        Assert.Equal("from-b", await ownerB.WaitAsync(token));
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal("from-b", await callC.WaitAsync(token));
        Assert.False(serverCEntered);
    }

    [Fact]
    public async Task CachesNullAndDefaultValues()
    {
        var token = TestContext.Current.CancellationToken;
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
    }

    [Fact]
    public async Task NullDriverComputesDirectly()
    {
        var token = TestContext.Current.CancellationToken;
        var nullStore = new CacheStore(new NullCache(), "demo:local", clock.Now, clock);
        Assert.Equal("direct", await nullStore.RememberAsync("k", TimeSpan.FromMinutes(1), () => Task.FromResult("direct"), token));
    }

    [Fact]
    public async Task SupportsNestedDifferentKeysAndReentrantSameKey()
    {
        var token = TestContext.Current.CancellationToken;
        var outer = await store.RememberAsync("outer", TimeSpan.FromMinutes(1), async () =>
        {
            var inner = await store.RememberAsync("inner", TimeSpan.FromMinutes(1), () => Task.FromResult("nested"), token).ConfigureAwait(true);
            var reentrant = await store.RememberAsync("outer", TimeSpan.FromMinutes(1), () => Task.FromResult("self"), token).ConfigureAwait(true);
            return $"{inner}:{reentrant}";
        }, token);
        Assert.Equal("nested:self", outer);
    }

    [Fact]
    public async Task DistinctScopesDoNotBlockEachOther()
    {
        var token = TestContext.Current.CancellationToken;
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
    }

    [Fact]
    public async Task InProcessWaiterFallsBackAfterBoundedWait()
    {
        var token = TestContext.Current.CancellationToken;
        var (stalledOwner, stalledGate) = await StartBlockedAsync("inproc-timeout", TimeSpan.FromMinutes(1), token);
        var timedOutWaiter = store.RememberAsync("inproc-timeout", TimeSpan.FromMinutes(1), () => Task.FromResult("inproc-fallback"), token);
        clock.Advance(TimeSpan.FromSeconds(5));
        Assert.Equal("inproc-fallback", await timedOutWaiter.WaitAsync(token));
        stalledGate.SetResult("stalled-done");
        Assert.Equal("stalled-done", await stalledOwner.WaitAsync(token));
    }

    [Fact]
    public async Task LockReleaseFailureDoesNotMaskComputedValue()
    {
        var token = TestContext.Current.CancellationToken;
        var flakyRelease = new FailingReleaseCacheDriver(backend);
        var flakyStore = new CacheStore(flakyRelease, "demo:flaky", clock.Now, clock);
        Assert.Equal("still-returned", await flakyStore.RememberAsync("rel-key", TimeSpan.FromMinutes(1), () => Task.FromResult("still-returned"), token));
    }

    [Fact]
    public async Task PostAcquireReadFailureReleasesLockImmediately()
    {
        var token = TestContext.Current.CancellationToken;
        var driver = new FailSecondGetDriver(backend);
        var flakyStore = new CacheStore(driver, "demo:production", clock.Now, clock);

        await Assert.ThrowsAsync<IOException>(() =>
            flakyStore.RememberAsync("read-fail", TimeSpan.FromMinutes(1), () => Task.FromResult("unused"), token));

        // Lock must have been released immediately so the next caller computes right away without waiting 5s.
        var recovered = await flakyStore.RememberAsync("read-fail", TimeSpan.FromMinutes(1), () => Task.FromResult("recovered"), token)
            .WaitAsync(TimeSpan.FromSeconds(2), token);
        Assert.Equal("recovered", recovered);
    }

    private sealed class FailSecondGetDriver(ICacheDriver inner) : ICacheDriver
    {
        public StoreReach Reach => inner.Reach;
        private int getCount;

        public Task<CacheEntry?> ExecuteAsync(CacheOperation operation, CancellationToken cancellationToken = default)
        {
            if (operation.Verb == CacheVerb.Get && Interlocked.Increment(ref getCount) == 2)
                return Task.FromException<CacheEntry?>(new IOException("post-acquire get failed"));
            return inner.ExecuteAsync(operation, cancellationToken);
        }
    }

    private sealed class FailingReleaseCacheDriver(ICacheDriver inner) : ICacheDriver
    {
        public StoreReach Reach => inner.Reach;
        public Task<CacheEntry?> ExecuteAsync(CacheOperation operation, CancellationToken cancellationToken = default) =>
            operation.Verb == CacheVerb.Release
                ? Task.FromException<CacheEntry?>(new IOException("release failed"))
                : inner.ExecuteAsync(operation, cancellationToken);
    }

    private sealed class GatedFirstLockDriver(ICacheDriver inner, TaskCompletionSource getCompleted, Task allowLock) : ICacheDriver
    {
        public StoreReach Reach => inner.Reach;
        private int gated;

        public async Task<CacheEntry?> ExecuteAsync(CacheOperation operation, CancellationToken cancellationToken = default)
        {
            if (operation.Verb == CacheVerb.Get)
            {
                var result = await inner.ExecuteAsync(operation, cancellationToken).ConfigureAwait(false);
                getCompleted.TrySetResult();
                return result;
            }

            if (operation.Verb == CacheVerb.Add && operation.Scope.StartsWith("locks:", StringComparison.Ordinal)
                && Interlocked.CompareExchange(ref gated, 1, 0) == 0)
            {
                await allowLock.ConfigureAwait(false);
            }

            return await inner.ExecuteAsync(operation, cancellationToken).ConfigureAwait(false);
        }
    }

    private Task<(Task<string> Call, TaskCompletionSource<string> Gate)> StartBlockedAsync(
        string key, TimeSpan ttl, CancellationToken cancellationToken) =>
        StartBlockedAsync(store, key, ttl, cancellationToken);

    private static async Task<(Task<string> Call, TaskCompletionSource<string> Gate)> StartBlockedAsync(
        CacheStore target, string key, TimeSpan ttl, CancellationToken cancellationToken)
    {
        var gate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var call = target.RememberAsync(key, ttl, () =>
        {
            started.TrySetResult();
            return gate.Task;
        }, cancellationToken);
        await started.Task.WaitAsync(cancellationToken).ConfigureAwait(true);
        return (call, gate);
    }

    private async Task WaitForPendingTimersAsync(int expected, CancellationToken cancellationToken)
    {
        var deadline = Stopwatch.StartNew();
        while (clock.PendingTimerCount < expected)
        {
            if (deadline.Elapsed > TimeSpan.FromSeconds(10))
                Assert.Fail($"Only {clock.PendingTimerCount} of {expected} callers are waiting.");
            await Task.Delay(TimeSpan.FromMilliseconds(1), cancellationToken).ConfigureAwait(true);
        }
    }

    private static Clock CreateFrozenClock()
    {
        var clock = new Clock();
        clock.Freeze(new DateTimeOffset(2031, 6, 1, 0, 0, 0, TimeSpan.Zero));
        return clock;
    }

    private sealed class CountingCacheDriver(ICacheDriver inner) : ICacheDriver
    {
        public StoreReach Reach => inner.Reach;
        private int total;
        private int gets;
        private int locks;

        public int TotalCalls => Volatile.Read(ref total);
        public int GetCalls => Volatile.Read(ref gets);
        public int LockCalls => Volatile.Read(ref locks);

        public void Reset()
        {
            Volatile.Write(ref total, 0);
            Volatile.Write(ref gets, 0);
            Volatile.Write(ref locks, 0);
        }

        public Task<CacheEntry?> ExecuteAsync(CacheOperation operation, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref total);
            if (operation.Verb == CacheVerb.Get)
                Interlocked.Increment(ref gets);
            if (operation.Scope.StartsWith("locks:", StringComparison.Ordinal))
                Interlocked.Increment(ref locks);
            return inner.ExecuteAsync(operation, cancellationToken);
        }
    }
}
