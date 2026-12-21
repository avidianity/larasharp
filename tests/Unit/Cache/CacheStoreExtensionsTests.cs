using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Cache.Drivers;
using System.Diagnostics;
using Xunit;

namespace Larasharp.Tests.Unit.Cache;

public sealed class CacheStoreExtensionsTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task SupportsTypedJsonPullHasMissingManyAndScopedStores()
    {
        var now = DateTimeOffset.UnixEpoch.AddHours(1);
        using var cache = new ArrayCache();
        var store = new CacheStore(cache, "app:test", () => now);
        var ttl = TimeSpan.FromMinutes(5);

        Assert.True(await store.MissingAsync("profile").ConfigureAwait(true));
        Assert.False(await store.HasAsync("profile").ConfigureAwait(true));
        Assert.Null(await store.GetAsync<Profile>("profile").ConfigureAwait(true));

        var profile = new Profile(42, "Ada");
        await store.PutAsync("profile", profile, ttl).ConfigureAwait(true);
        Assert.True(await store.HasAsync("profile").ConfigureAwait(true));
        Assert.False(await store.MissingAsync("profile").ConfigureAwait(true));
        Assert.Equal(profile, await store.GetAsync<Profile>("profile").ConfigureAwait(true));
        Assert.False(await store.AddAsync("profile", new Profile(1, "Other"), ttl).ConfigureAwait(true));
        Assert.True(await store.AddAsync("second", new Profile(7, "Grace"), ttl).ConfigureAwait(true));

        Assert.Equal(profile, await store.PullAsync<Profile>("profile").ConfigureAwait(true));
        Assert.Null(await store.PullAsync<Profile>("profile").ConfigureAwait(true));
        Assert.True(await store.MissingAsync("profile").ConfigureAwait(true));

        var computed = 0;
        var first = await store.RememberAsync("memo", ttl, () =>
        {
            computed++;
            return Task.FromResult(new Profile(9, "Linus"));
        }).ConfigureAwait(true);
        var second = await store.RememberAsync("memo", ttl, () =>
        {
            computed++;
            return Task.FromResult(new Profile(10, "Never"));
        }).ConfigureAwait(true);
        Assert.Equal(1, computed);
        Assert.Equal(first, second);

        await store.PutManyAsync([new("k1", "v1"), new("k2", "v2")], ttl).ConfigureAwait(true);
        var many = await store.ManyAsync(["k1", "k2", "k3"]).ConfigureAwait(true);
        Assert.Equal("v1", many["k1"]);
        Assert.Equal("v2", many["k2"]);
        Assert.Null(many["k3"]);
        await store.ForgetManyAsync(["k1", "k2"]).ConfigureAwait(true);
        Assert.True(await store.MissingAsync("k1").ConfigureAwait(true));

        var tenantA = store.Scoped("tenant-a");
        var tenantB = store.Scoped("tenant-b");
        await tenantA.PutAsync("flag", "on", ttl).ConfigureAwait(true);
        Assert.Equal("on", await tenantA.GetAsync("flag").ConfigureAwait(true));
        Assert.Null(await tenantB.GetAsync("flag").ConfigureAwait(true));
        Assert.Throws<ArgumentException>(() => store.Scoped(" "));
    }

    [Fact]
    public async Task FlexibleServesFreshAndStaleValuesWithSingleFlightRefresh()
    {
        var now = DateTimeOffset.UnixEpoch.AddHours(1);
        using var cache = new ArrayCache();
        var store = new CacheStore(cache, "app:flex", () => now);
        var fresh = TimeSpan.FromSeconds(10);
        var stale = TimeSpan.FromSeconds(60);

        var calls = 0;
        var initial = await store.FlexibleAsync("rate", fresh, stale, () =>
        {
            calls++;
            return Task.FromResult(100);
        }).ConfigureAwait(true);
        Assert.Equal(100, initial);
        Assert.Equal(1, calls);

        // Within fresh window: no refresh triggered.
        Task? refreshTask = null;
        var freshHit = await store.FlexibleAsync("rate", fresh, stale, () =>
        {
            calls++;
            return Task.FromResult(999);
        }, onBackgroundRefresh: t => refreshTask = t).ConfigureAwait(true);
        Assert.Equal(100, freshHit);
        Assert.Null(refreshTask);

        // Past fresh window, within stale window: serves stale 100 and refreshes in background to 200.
        now = now.AddSeconds(15);
        var gate = new TaskCompletionSource<int>();
        var staleHit = await store.FlexibleAsync("rate", fresh, stale, () =>
        {
            calls++;
            return gate.Task;
        }, onBackgroundRefresh: t => refreshTask = t).ConfigureAwait(true);
        Assert.Equal(100, staleHit);
        Assert.NotNull(refreshTask);

        // Concurrent stale hit skips duplicate refresh because single-flight lock is held.
        Task? skippedRefresh = null;
        var concurrentHit = await store.FlexibleAsync("rate", fresh, stale, () =>
        {
            calls++;
            return Task.FromResult(300);
        }, onBackgroundRefresh: t => skippedRefresh = t).ConfigureAwait(true);
        Assert.Equal(100, concurrentHit);
        await skippedRefresh!.ConfigureAwait(true);
        Assert.Equal(2, calls);

        gate.SetResult(200);
        await refreshTask.ConfigureAwait(true);
        Assert.Equal(200, await store.FlexibleAsync("rate", fresh, stale, () => Task.FromResult(400)).ConfigureAwait(true));

        // Failing background refresh preserves stale value cleanly.
        now = now.AddSeconds(15);
        Task? failingRefresh = null;
        var staleBeforeError = await store.FlexibleAsync<int>("rate", fresh, stale, () => throw new IOException("upstream down"),
            onBackgroundRefresh: t => failingRefresh = t).ConfigureAwait(true);
        Assert.Equal(200, staleBeforeError);
        await failingRefresh!.ConfigureAwait(true);
        Assert.Equal(200, (await store.FlexibleAsync("rate", fresh, stale, () => Task.FromResult(500), onBackgroundRefresh: _ => { }).ConfigureAwait(true)));

        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() =>
            store.FlexibleAsync("rate", stale, fresh, () => Task.FromResult(1))).ConfigureAwait(true);
    }

    [Fact]
    public async Task CacheLockSupportsAcquireDisposeBlockTimeoutAndRun()
    {
        var now = DateTimeOffset.UnixEpoch.AddHours(1);
        using var cache = new ArrayCache();
        var store = new CacheStore(cache, "app:lock", () => now);
        var cacheLock = store.Lock("job:1", TimeSpan.FromSeconds(10));

        var first = await cacheLock.AcquireAsync().ConfigureAwait(true);
        Assert.NotNull(first);
        Assert.Equal("job:1", first.Key);
        Assert.False(first.Released);
        Assert.Null(await cacheLock.AcquireAsync().ConfigureAwait(true));

        await Assert.ThrowsAsync<TimeoutException>(() =>
            cacheLock.BlockAsync(TimeSpan.Zero, TimeSpan.FromMilliseconds(1), Token)).ConfigureAwait(true);

        var releaseTask = Task.Run(async () =>
        {
            await Task.Delay(15, Token).ConfigureAwait(false);
            await first.DisposeAsync().ConfigureAwait(false);
        }, Token);

        var result = await cacheLock.RunAsync(TimeSpan.FromSeconds(2), _ => Task.FromResult("done"), TimeSpan.FromMilliseconds(5), Token).ConfigureAwait(true);
        await releaseTask.ConfigureAwait(true);
        Assert.Equal("done", result);
        var ran = false;
        await cacheLock.RunAsync(TimeSpan.FromSeconds(1), _ =>
        {
            ran = true;
            return Task.CompletedTask;
        }, TimeSpan.FromMilliseconds(5), Token).ConfigureAwait(true);
        Assert.True(ran);
        Assert.True(first.Released);
        Assert.False(await first.ReleaseAsync().ConfigureAwait(true));

        // Lock was released by RunAsync so it can be acquired again immediately.
        var second = await cacheLock.AcquireAsync().ConfigureAwait(true);
        Assert.NotNull(second);
        await second.DisposeAsync().ConfigureAwait(true);
    }

    [Fact]
    public async Task FlexibleSwallowsLockFailuresAndCacheLockCapsSleepToRemainingTimeout()
    {
        var now = DateTimeOffset.UnixEpoch.AddHours(1);
        using var inner = new ArrayCache();
        var failAcquire = false;
        var failRelease = false;
        var driver = new FaultingLockDriver(inner, () => failAcquire, () => failRelease);
        var store = new CacheStore(driver, "app:flex-err", () => now);
        var fresh = TimeSpan.FromSeconds(10);
        var stale = TimeSpan.FromSeconds(60);

        Assert.Equal(10, await store.FlexibleAsync("k", fresh, stale, () => Task.FromResult(10)).ConfigureAwait(true));
        now = now.AddSeconds(15);

        failAcquire = true;
        Task? acquireRefresh = null;
        Assert.Equal(10, await store.FlexibleAsync("k", fresh, stale, () => Task.FromResult(20),
            onBackgroundRefresh: t => acquireRefresh = t).ConfigureAwait(true));
        Assert.NotNull(acquireRefresh);
        await acquireRefresh.ConfigureAwait(true);
        Assert.True(acquireRefresh.IsCompletedSuccessfully);

        failAcquire = false;
        failRelease = true;
        Task? releaseRefresh = null;
        Assert.Equal(10, await store.FlexibleAsync("k", fresh, stale, () => Task.FromResult(30),
            onBackgroundRefresh: t => releaseRefresh = t).ConfigureAwait(true));
        Assert.NotNull(releaseRefresh);
        await releaseRefresh.ConfigureAwait(true);
        Assert.True(releaseRefresh.IsCompletedSuccessfully);

        failRelease = false;
        var cacheLock = store.Lock("short-wait", TimeSpan.FromSeconds(10));
        var held = await cacheLock.AcquireAsync().ConfigureAwait(true);
        Assert.NotNull(held);
        await using (held.ConfigureAwait(true))
        {
            var started = Stopwatch.GetTimestamp();
            await Assert.ThrowsAsync<TimeoutException>(() =>
                cacheLock.BlockAsync(TimeSpan.FromMilliseconds(25), TimeSpan.FromMilliseconds(400), Token)).ConfigureAwait(true);
            Assert.True(Stopwatch.GetElapsedTime(started) < TimeSpan.FromMilliseconds(250));
        }
    }

    private sealed class FaultingLockDriver(ArrayCache inner, Func<bool> failAcquire, Func<bool> failRelease) : ICacheDriver
    {
        public Task<string?> ExecuteAsync(CacheOperation operation)
        {
            if (operation.Scope.StartsWith("locks:", StringComparison.Ordinal))
            {
                if (operation.Verb == "add" && failAcquire())
                    throw new IOException("lock acquire boom");
                if (operation.Verb == "release" && failRelease())
                    throw new IOException("lock release boom");
            }
            return inner.ExecuteAsync(operation);
        }
    }

    private sealed record Profile(int Id, string Name);
}
