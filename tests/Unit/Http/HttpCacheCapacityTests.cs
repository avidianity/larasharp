using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Exceptions;
using Larasharp.Tests.Support.Http;
using System.Diagnostics;
using Xunit;

namespace Larasharp.Tests.Unit.Http;

public sealed class HttpCacheCapacityTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static readonly CacheOperation Read = new("scope", "key", CacheVerb.Get);

    [Fact]
    public async Task HealthyBurstsWaitForCapacity()
    {
        var driver = new BurstDriver();
        var cache = new HttpCache(driver);
        await Task.WhenAll(Enumerable.Range(0, 500).Select(_ => cache.ExecuteAsync(Read, Token))).ConfigureAwait(true);
        Assert.InRange(driver.Peak, 1, 64);
        Assert.Equal(500, driver.Calls);
    }

    [Fact]
    public async Task StalledCallsKeepTheirPlacesAfterCancellation()
    {
        var driver = new BurstDriver { Block = true };
        var cache = new HttpCache(driver);
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var calls = Enumerable.Range(0, 64).Select(_ => cache.ExecuteAsync(Read, caller.Token)).ToArray();
        try
        {
            await driver.Full.Task.WaitAsync(TimeSpan.FromSeconds(4), Token).ConfigureAwait(true);
            await caller.CancelAsync().ConfigureAwait(true);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Task.WhenAll(calls)).ConfigureAwait(true);
            var timer = Stopwatch.StartNew();
            var error = await Assert.ThrowsAsync<HttpException>(() => cache.ExecuteAsync(Add(100), Token)).ConfigureAwait(true);
            Assert.Equal(503, error.Status);
            Assert.InRange(timer.Elapsed.TotalSeconds, 1.8, 3.5);
            using var waiting = new CancellationTokenSource();
            var next = cache.ExecuteAsync(Add(101), waiting.Token);
            await waiting.CancelAsync().ConfigureAwait(true);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => next.WaitAsync(TimeSpan.FromSeconds(1), Token)).ConfigureAwait(true);
            Assert.Equal(64, driver.Calls);
        }
        finally
        {
            driver.Resume.TrySetResult();
            await cache.StopAsync(Token).ConfigureAwait(true);
        }
    }

    [Fact]
    public async Task PendingReleasesLeaveRoomForNewRequests()
    {
        var driver = new RecoveryDriver();
        var cache = new HttpCache(driver);
        try
        {
            for (var i = 0; i < 128; i++)
                await Assert.ThrowsAsync<HttpException>(() => cache.ExecuteAsync(Add(i), Token)).ConfigureAwait(true);
            Assert.Equal(128, driver.Adds);
            driver.Online = true;
            Assert.NotNull(await cache.ExecuteAsync(Read, Token).WaitAsync(TimeSpan.FromSeconds(1), Token).ConfigureAwait(true));
            await driver.Finished.Task.WaitAsync(TimeSpan.FromSeconds(5), Token).ConfigureAwait(true);
            Assert.Equal(128, driver.Released.Count);
        }
        finally
        {
            await cache.StopAsync(Token).ConfigureAwait(true);
        }
    }

    [Fact]
    public async Task StopWarnsOnceWhenTheStoreNeverRecovers()
    {
        var driver = new RecoveryDriver { Stall = true };
        using var log = new LogCapture(LogLevel.Warning);
        var cache = new HttpCache(driver, log.CreateLogger("test"));
        for (var i = 0; i < 4; i++)
            await Assert.ThrowsAsync<HttpException>(() => cache.ExecuteAsync(Add(i), Token)).ConfigureAwait(true);
        await driver.Releasing.Task.WaitAsync(TimeSpan.FromSeconds(3), Token).ConfigureAwait(true);
        var timer = Stopwatch.StartNew();
        await cache.StopAsync(Token).WaitAsync(Token).ConfigureAwait(true);
        TestContext.Current.TestOutputHelper!.WriteLine($"Unreachable store stop {timer.ElapsedMilliseconds} ms");
        Assert.True(timer.Elapsed.TotalSeconds >= 9.5);
        Assert.Contains("4", Assert.Single(log.Errors), StringComparison.Ordinal);
        await driver.Canceled.Task.WaitAsync(TimeSpan.FromSeconds(3), Token).ConfigureAwait(true);
        await Assert.ThrowsAsync<HttpException>(() => cache.ExecuteAsync(Read, Token)).ConfigureAwait(true);
    }

    [Fact]
    public async Task ThrottleDisposalDoesNotWaitForAnUnrelatedHit()
    {
        var driver = new BurstDriver { Block = true };
        var store = new Larasharp.Framework.Http.RateLimiting.CacheThrottleStore(driver, "prefix", TimeProvider.System);
        await using var cleanup = store.ConfigureAwait(true);
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var hit = store.DecrementAsync("api", "caller", caller.Token).AsTask();
        try
        {
            await driver.Started.Task.WaitAsync(Token).ConfigureAwait(true);
            await caller.CancelAsync().ConfigureAwait(true);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => hit).ConfigureAwait(true);
            await store.DisposeAsync().ConfigureAwait(true);
            driver.Resume.TrySetResult();
            var calls = driver.Calls;
            await Assert.ThrowsAsync<HttpException>(() => store.DecrementAsync("api", "caller", Token).AsTask()).ConfigureAwait(true);
            Assert.Equal(calls, driver.Calls);
        }
        finally
        {
            driver.Resume.TrySetResult();
        }
    }

    [Fact]
    public async Task OverflowWarnsWithoutDisclosingTheClaim()
    {
        var driver = new RecoveryDriver { Stall = true };
        using var log = new LogCapture(LogLevel.Warning);
        var releases = new ClaimReleases(driver, log.CreateLogger("test"));
        await using var cleanup = releases.ConfigureAwait(true);
        for (var i = 0; i < 1024; i++)
        {
            releases.BeginAdd();
            releases.FinishAdd(Add(i), Stopwatch.GetTimestamp());
        }
        await driver.Releasing.Task.WaitAsync(TimeSpan.FromSeconds(3), Token).ConfigureAwait(true);
        Assert.Empty(log.Errors);
        releases.BeginAdd();
        releases.FinishAdd(Add(1024), Stopwatch.GetTimestamp());
        var warning = Assert.Single(log.Errors);
        Assert.Contains("queue is full", warning, StringComparison.Ordinal);
        Assert.DoesNotContain("key1024", warning, StringComparison.Ordinal);
        Assert.DoesNotContain("owner1024", warning, StringComparison.Ordinal);
        await releases.DisposeAsync().ConfigureAwait(true);
        await driver.Canceled.Task.WaitAsync(TimeSpan.FromSeconds(3), Token).ConfigureAwait(true);
        Assert.Single(log.Errors, line => line.Contains("cleanup canceled. 1024 uncertain", StringComparison.Ordinal));
    }

    private static CacheOperation Add(int index) => new("scope", "key" + index, CacheVerb.Add, "owner" + index, TimeSpan.FromDays(1));

    private sealed class BurstDriver : ICacheDriver
    {
        private int active;
        internal int Calls;
        internal int Peak;
        internal bool Block;
        internal readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Full = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Resume = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public StoreReach Reach => StoreReach.Everywhere;

        public async Task<CacheEntry?> ExecuteAsync(CacheOperation operation, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref Calls);
            Started.TrySetResult();
            var count = Interlocked.Increment(ref active);
            lock (Full)
                Peak = Math.Max(Peak, count);
            if (count == 64)
                Full.TrySetResult();
            if (Block)
                await Resume.Task.ConfigureAwait(false);
            else
                await Task.Delay(20, cancellationToken).ConfigureAwait(false);
            Interlocked.Decrement(ref active);
            return null;
        }
    }

    private sealed class RecoveryDriver : ICacheDriver
    {
        internal volatile bool Online;
        internal bool Stall;
        internal int Adds;
        internal readonly HashSet<string> Released = [];
        internal readonly TaskCompletionSource Finished = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Releasing = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource Canceled = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public StoreReach Reach => StoreReach.Everywhere;

        public async Task<CacheEntry?> ExecuteAsync(CacheOperation operation, CancellationToken cancellationToken = default)
        {
            if (operation.Verb == CacheVerb.Add)
                Interlocked.Increment(ref Adds);
            if (operation.Verb == CacheVerb.Release)
            {
                Releasing.TrySetResult();
                if (Stall)
                {
                    try
                    {
                        await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        Canceled.TrySetResult();
                        throw;
                    }
                }
                if (Online)
                {
                    lock (Released)
                    {
                        Released.Add(operation.Expected!);
                        if (Released.Count == 128)
                            Finished.TrySetResult();
                    }
                    return null;
                }
            }
            return Online ? new CacheEntry("1", TimeSpan.FromMinutes(1)) : throw new IOException();
        }
    }
}
