using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Exceptions;
using Xunit;

namespace Larasharp.Tests.Unit.Http;

public sealed class HttpCacheBlockingTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ALocalStoreThatBlocksItsThreadsKeepsTheLimitAndThePoolFree()
    {
        using var driver = new BlockingDriver();
        var cache = new HttpCache(driver);
        var calls = Enumerable.Range(0, 64).Select(_ => Assert.ThrowsAsync<HttpException>(() =>
            cache.ExecuteAsync(new("scope", "key", CacheVerb.Get), Token))).ToArray();
        try
        {
            var errors = await Task.WhenAll(calls).WaitAsync(TimeSpan.FromSeconds(4), Token).ConfigureAwait(true);
            Assert.All(errors, error => Assert.Equal(503, error.Status));
            Assert.Equal(0, driver.PoolCalls);
        }
        finally
        {
            driver.Resume.Set();
            await cache.StopAsync(Token).ConfigureAwait(true);
            await driver.Drained.Task.WaitAsync(TimeSpan.FromSeconds(10), Token).ConfigureAwait(true);
        }
    }

    /// <summary>Waits on its thread, as SQLite does for the lock of another process.</summary>
    private sealed class BlockingDriver : ICacheDriver, IDisposable
    {
        private int left = 64;
        internal int PoolCalls;
        internal readonly ManualResetEvent Resume = new(false);
        internal readonly TaskCompletionSource Drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public StoreReach Reach => StoreReach.Machine;
        public bool BlocksThreads => true;

        public Task<CacheEntry?> ExecuteAsync(CacheOperation operation, CancellationToken cancellationToken = default)
        {
            if (Thread.CurrentThread.IsThreadPoolThread)
                Interlocked.Increment(ref PoolCalls);
            Resume.WaitOne();
            if (Interlocked.Decrement(ref left) == 0)
                Drained.TrySetResult();
            return Task.FromResult<CacheEntry?>(null);
        }

        public void Dispose() => Resume.Dispose();
    }
}
