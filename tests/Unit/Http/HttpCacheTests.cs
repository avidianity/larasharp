using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Exceptions;
using Larasharp.Framework.Http.Idempotency;
using Xunit;

namespace Larasharp.Tests.Unit.Http;

public sealed class HttpCacheTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AFailedClaimReleasesOnlyItsOwnLateWrite(bool cancel)
    {
        var driver = new DelayedDriver();
        var store = new CacheIdempotencyClaimStore(driver, "scope", TimeSpan.FromMinutes(1));
        await using var cleanup = store.ConfigureAwait(true);
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var pending = store.ClaimAsync("order", "fingerprint", caller.Token);
        await driver.Started.Task.WaitAsync(TimeSpan.FromSeconds(3), Token).ConfigureAwait(true);
        if (cancel)
        {
            await caller.CancelAsync().ConfigureAwait(true);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pending.WaitAsync(TimeSpan.FromSeconds(3), Token)).ConfigureAwait(true);
        }
        else
        {
            driver.Finish.TrySetException(new IOException("private details"));
            var error = await Assert.ThrowsAsync<HttpException>(() => pending).ConfigureAwait(true);
            Assert.Equal(503, error.Status);
        }
        driver.Finish.TrySetResult(new CacheEntry("added", TimeSpan.FromMinutes(1)));
        var release = await driver.Released.Task.WaitAsync(TimeSpan.FromSeconds(4), Token).ConfigureAwait(true);
        Assert.Equal(driver.Add!.Value, release.Expected);
        Assert.Equal(driver.Add.Key, release.Key);
        Assert.Equal(driver.Add.Scope, release.Scope);
        Assert.Equal(3, driver.Attempts);
    }

    [Fact]
    public async Task StuckWorkHasALimit()
    {
        var driver = new DelayedDriver();
        var cache = new HttpCache(driver);
        try
        {
            var calls = Enumerable.Range(0, 256).Select(_ => Assert.ThrowsAsync<HttpException>(() =>
                cache.ExecuteAsync(new("scope", "key", CacheVerb.Get), Token)));
            await Task.WhenAll(calls).WaitAsync(TimeSpan.FromSeconds(4), Token).ConfigureAwait(true);
            Assert.InRange(driver.Calls, 1, 255);
        }
        finally
        {
            driver.Finish.TrySetResult(null);
        }
    }

    private sealed class DelayedDriver : ICacheDriver
    {
        internal readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource<CacheEntry?> Finish = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource<CacheOperation> Released = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal int Attempts;
        internal int Calls;
        internal CacheOperation? Add;

        public StoreReach Reach => StoreReach.Everywhere;

        public Task<CacheEntry?> ExecuteAsync(CacheOperation operation, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref Calls);
            if (operation.Verb != CacheVerb.Release)
            {
                Add = operation;
                Started.TrySetResult();
                return Finish.Task;
            }
            if (++Attempts < 3)
                throw new IOException();
            Released.TrySetResult(operation);
            return Task.FromResult<CacheEntry?>(null);
        }
    }
}
