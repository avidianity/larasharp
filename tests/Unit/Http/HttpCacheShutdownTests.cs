using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Http;
using Larasharp.Framework.Http.Exceptions;
using Larasharp.Framework.Http.Idempotency;
using Larasharp.Framework.Http.RateLimiting;
using Larasharp.Tests.Support.Http;
using Xunit;

namespace Larasharp.Tests.Unit.Http;

public sealed class HttpCacheShutdownTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("dispose")]
    [InlineData("already canceled")]
    [InlineData("cancel during stop")]
    public async Task ShutdownHonorsTheHostDeadline(string mode)
    {
        var shutdown = new HttpCacheShutdown();
        var driver = new BlockedAdd();
        using var logs = new LogCapture(LogLevel.Warning);
        using var factory = LoggerFactory.Create(builder => builder.AddProvider(logs));
        var store = new CacheIdempotencyClaimStore(driver, "scope", TimeSpan.FromDays(1),
            factory.CreateLogger<CacheIdempotencyClaimStore>());
        await using var cleanup = store.ConfigureAwait(true);
        shutdown.Track(store);
        using var caller = CancellationTokenSource.CreateLinkedTokenSource(Token);
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Token);
        var request = store.ClaimAsync("private", "fingerprint", caller.Token);
        try
        {
            await driver.Started.Task.WaitAsync(Token).ConfigureAwait(true);
            await caller.CancelAsync().ConfigureAwait(true);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request).ConfigureAwait(true);
            if (mode == "already canceled")
                await deadline.CancelAsync().ConfigureAwait(true);
            var stop = mode == "dispose" ? Task.CompletedTask : shutdown.StoppedAsync(deadline.Token);
            var disposal = store.DisposeAsync().AsTask();
            if (mode == "cancel during stop")
            {
                Assert.False(stop.IsCompleted);
                Assert.False(disposal.IsCompleted);
                await deadline.CancelAsync().ConfigureAwait(true);
            }
            else
            {
                Assert.True(disposal.IsCompletedSuccessfully);
            }
            await Task.WhenAll(stop, disposal).WaitAsync(Token).ConfigureAwait(true);
            Assert.Same(disposal, store.DisposeAsync().AsTask());
            var warning = Assert.Single(logs.Errors);
            Assert.Contains("cleanup canceled. 1 uncertain", warning, StringComparison.Ordinal);
            Assert.DoesNotContain("private", warning, StringComparison.Ordinal);
        }
        finally
        {
            driver.Finish.TrySetResult(null);
        }
    }

    [Fact]
    public async Task AStoreRegisteredAfterShutdownCannotStartWork()
    {
        var shutdown = new HttpCacheShutdown();
        await shutdown.StoppedAsync(Token).ConfigureAwait(true);
        var driver = new BlockedAdd();
        driver.Finish.SetResult(null);
        var store = new CacheThrottleStore(driver, "scope", TimeProvider.System);
        shutdown.Track(store);
        await using var lifetime = store.ConfigureAwait(true);
        await Assert.ThrowsAsync<HttpException>(() => store.DecrementAsync("api", "caller", Token).AsTask()).ConfigureAwait(true);
        Assert.False(driver.Started.Task.IsCompleted);
    }

    private sealed class BlockedAdd : ICacheDriver
    {
        internal readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal readonly TaskCompletionSource<CacheEntry?> Finish = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public StoreReach Reach => StoreReach.Everywhere;

        public Task<CacheEntry?> ExecuteAsync(CacheOperation operation, CancellationToken cancellationToken = default)
        {
            Started.TrySetResult();
            return Finish.Task;
        }
    }
}
