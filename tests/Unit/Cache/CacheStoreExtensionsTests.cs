using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Cache.Drivers;
using Larasharp.Framework.Support;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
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

        Assert.True(await store.MissingAsync("profile", TestContext.Current.CancellationToken).ConfigureAwait(true));
        Assert.False(await store.HasAsync("profile", TestContext.Current.CancellationToken).ConfigureAwait(true));
        Assert.Null(await store.GetAsync<Profile>("profile", cancellationToken: TestContext.Current.CancellationToken).ConfigureAwait(true));

        var profile = new Profile(42, "Ada");
        await store.PutAsync("profile", profile, ttl).ConfigureAwait(true);
        Assert.True(await store.HasAsync("profile", TestContext.Current.CancellationToken).ConfigureAwait(true));
        Assert.False(await store.MissingAsync("profile", TestContext.Current.CancellationToken).ConfigureAwait(true));
        Assert.Equal(profile, await store.GetAsync<Profile>("profile", cancellationToken: TestContext.Current.CancellationToken).ConfigureAwait(true));
        Assert.False(await store.AddAsync("profile", new Profile(1, "Other"), ttl).ConfigureAwait(true));
        Assert.True(await store.AddAsync("second", new Profile(7, "Grace"), ttl).ConfigureAwait(true));

        Assert.Equal(profile, await store.PullAsync<Profile>("profile", cancellationToken: TestContext.Current.CancellationToken).ConfigureAwait(true));
        Assert.Null(await store.PullAsync<Profile>("profile", cancellationToken: TestContext.Current.CancellationToken).ConfigureAwait(true));
        Assert.True(await store.MissingAsync("profile", TestContext.Current.CancellationToken).ConfigureAwait(true));

        var computed = 0;
        var first = await store.RememberAsync("memo", ttl, () =>
        {
            computed++;
            return Task.FromResult(new Profile(9, "Linus"));
        }, cancellationToken: Token).ConfigureAwait(true);
        var second = await store.RememberAsync("memo", ttl, () =>
        {
            computed++;
            return Task.FromResult(new Profile(10, "Never"));
        }, cancellationToken: Token).ConfigureAwait(true);
        Assert.Equal(1, computed);
        Assert.Equal(first, second);

        await store.PutManyAsync([new("k1", "v1"), new("k2", "v2")], ttl, TestContext.Current.CancellationToken).ConfigureAwait(true);
        var many = await store.ManyAsync(["k1", "k2", "k3"], TestContext.Current.CancellationToken).ConfigureAwait(true);
        Assert.Equal("v1", many["k1"]);
        Assert.Equal("v2", many["k2"]);
        Assert.Null(many["k3"]);
        await store.ForgetManyAsync(["k1", "k2"], TestContext.Current.CancellationToken).ConfigureAwait(true);
        Assert.True(await store.MissingAsync("k1", TestContext.Current.CancellationToken).ConfigureAwait(true));

        var tenantA = store.Scoped("tenant-a");
        var tenantB = store.Scoped("tenant-b");
        await tenantA.PutAsync("flag", "on", ttl, TestContext.Current.CancellationToken).ConfigureAwait(true);
        Assert.Equal("on", await tenantA.GetAsync("flag", TestContext.Current.CancellationToken).ConfigureAwait(true));
        Assert.Null(await tenantB.GetAsync("flag", TestContext.Current.CancellationToken).ConfigureAwait(true));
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
        var refreshStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gate = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var staleHit = await store.FlexibleAsync("rate", fresh, stale, () =>
        {
            calls++;
            refreshStarted.TrySetResult();
            return gate.Task;
        }, onBackgroundRefresh: t => refreshTask = t).ConfigureAwait(true);
        Assert.Equal(100, staleHit);
        Assert.NotNull(refreshTask);
        await refreshStarted.Task.WaitAsync(TimeSpan.FromSeconds(60), Token).ConfigureAwait(true);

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
        Task? postErrorRefresh = null;
        Assert.Equal(200, (await store.FlexibleAsync("rate", fresh, stale, () => Task.FromResult(500), onBackgroundRefresh: t => postErrorRefresh = t).ConfigureAwait(true)));
        await postErrorRefresh!.ConfigureAwait(true);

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

        var first = await cacheLock.AcquireAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);
        Assert.NotNull(first);
        Assert.Equal("job:1", first.Key);
        Assert.False(first.Released);
        Assert.Null(await cacheLock.AcquireAsync(TestContext.Current.CancellationToken).ConfigureAwait(true));

        await Assert.ThrowsAsync<TimeoutException>(() =>
            cacheLock.BlockAsync(TimeSpan.Zero, TimeSpan.FromMilliseconds(1), Token)).ConfigureAwait(true);

        var releaseTask = Task.Run(async () =>
        {
            await Task.Delay(15, Token).ConfigureAwait(false);
            await first.DisposeAsync().ConfigureAwait(false);
        }, Token);

        var result = await cacheLock.RunAsync(TimeSpan.FromSeconds(30), _ => Task.FromResult("done"), TimeSpan.FromMilliseconds(5), Token).ConfigureAwait(true);
        await releaseTask.ConfigureAwait(true);
        Assert.Equal("done", result);
        var ran = false;
        await cacheLock.RunAsync(TimeSpan.FromSeconds(30), _ =>
        {
            ran = true;
            return Task.CompletedTask;
        }, TimeSpan.FromMilliseconds(5), Token).ConfigureAwait(true);
        Assert.True(ran);
        Assert.True(first.Released);
        Assert.False(await first.ReleaseAsync(TestContext.Current.CancellationToken).ConfigureAwait(true));

        // Lock was released by RunAsync so it can be acquired again immediately.
        var second = await cacheLock.AcquireAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);
        Assert.NotNull(second);
        await second.DisposeAsync().ConfigureAwait(true);
    }

    [Fact]
    public async Task FlexibleFactoryWithServicesNeedsTheCacheManager()
    {
        using var cache = new ArrayCache();
        var store = new CacheStore(cache, "app:flex", () => DateTimeOffset.UnixEpoch);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => store.FlexibleAsync(
            "k", TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), static (IServiceProvider _) => Task.FromResult(1))).ConfigureAwait(true);

        Assert.Contains("CacheManager", error.Message, StringComparison.Ordinal);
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
        var clock = new Clock();
        clock.Freeze(DateTimeOffset.UnixEpoch);
        var cacheLock = store.Lock("short-wait", TimeSpan.FromSeconds(10)).WithTime(clock);
        var held = await cacheLock.AcquireAsync(TestContext.Current.CancellationToken).ConfigureAwait(true);
        Assert.NotNull(held);
        await using (held.ConfigureAwait(true))
        {
            var blocked = cacheLock.BlockAsync(TimeSpan.FromMilliseconds(25), TimeSpan.FromMilliseconds(400), Token);
            clock.Advance(TimeSpan.FromMilliseconds(25));
            await Assert.ThrowsAsync<TimeoutException>(() => blocked).ConfigureAwait(true);
        }
    }

    [Fact]
    public async Task FlexibleOffloadsWithoutExecutionContextCapsLockTtlAndDoubleChecksFreshness()
    {
        var now = DateTimeOffset.UnixEpoch.AddHours(1);
        using var inner = new ArrayCache();
        var lockDurations = new List<long>();
        var observingDriver = new ObservingDriver(inner, op =>
        {
            if (op.Scope.StartsWith("locks:", StringComparison.Ordinal) && op.Verb == CacheVerb.Add)
                lockDurations.Add((long)op.Lifetime!.Value.TotalMilliseconds);
        });
        var store = new CacheStore(observingDriver, "app:flex-hard", () => now);
        var fresh = TimeSpan.FromSeconds(10);
        var longStale = TimeSpan.FromHours(6);

        Assert.Equal(1, await store.FlexibleAsync("k", fresh, longStale, () => Task.FromResult(1)).ConfigureAwait(true));
        now = now.AddSeconds(15);

        // Synchronous factory work must not block stale caller and AsyncLocal must not leak.
        var ambient = new AsyncLocal<string?> { Value = "caller-context" };
        string? observedAmbient = "unassigned";
        using var blockFactory = new ManualResetEventSlim(false);
        Task? refresh = null;
        var stale = await store.FlexibleAsync("k", fresh, longStale, () =>
        {
            observedAmbient = ambient.Value;
            blockFactory.Wait(TimeSpan.FromSeconds(60), Token);
            return Task.FromResult(2);
        }, onBackgroundRefresh: t => refresh = t).ConfigureAwait(true);
        Assert.Equal(1, stale);
        Assert.NotNull(refresh);
        blockFactory.Set();
        await refresh.ConfigureAwait(true);
        Assert.Null(observedAmbient);
        Assert.Single(lockDurations);
        Assert.True(lockDurations[0] <= 30_000L, $"Expected lock TTL <= 30000ms, got {lockDurations[0]}ms.");

        // Double-check after lock acquisition: if entry became fresh before lock acquired, factory is skipped.
        now = now.AddSeconds(15);
        var delayedAcquire = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var lockReached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var gatingDriver = new GatingLockDriver(inner, lockReached, delayedAcquire);
        var gatedStore = new CacheStore(gatingDriver, "app:flex-hard", () => now);
        var factoryCalls = 0;
        Task? secondRefresh = null;
        var staleAgain = await gatedStore.FlexibleAsync("k", fresh, longStale, () =>
        {
            factoryCalls++;
            return Task.FromResult(999);
        }, onBackgroundRefresh: t => secondRefresh = t).ConfigureAwait(true);
        Assert.Equal(2, staleAgain);
        await lockReached.Task.WaitAsync(TimeSpan.FromSeconds(60), Token).ConfigureAwait(true);

        // Another worker refreshes the key before the gated refresh acquires the lock.
        await store.PutAsync("k", $"{(now + fresh).ToUnixTimeMilliseconds()}:3", longStale, TestContext.Current.CancellationToken).ConfigureAwait(true);
        delayedAcquire.SetResult();
        await secondRefresh!.ConfigureAwait(true);
        Assert.Equal(0, factoryCalls);
    }

    [Fact]
    public async Task FlexibleDoesNotCollideWithUserFlexibleLockAndSerializesOnlyTargetType()
    {
        var now = DateTimeOffset.UnixEpoch.AddHours(1);
        using var cache = new ArrayCache();
        var store = new CacheStore(cache, "app:flex-aot", () => now);
        var fresh = TimeSpan.FromSeconds(10);
        var stale = TimeSpan.FromSeconds(60);

        // Resolver that only knows Profile; any attempt to serialize a wrapper Entry<Profile> will fail.
        var restrictedOptions = new JsonSerializerOptions
        {
            TypeInfoResolver = new SingleTypeResolver(typeof(Profile)),
        };

        var initial = await store.FlexibleAsync("item", fresh, stale, () => Task.FromResult(new Profile(1, "Ada")), restrictedOptions).ConfigureAwait(true);
        Assert.Equal(new Profile(1, "Ada"), initial);

        // Holding a user lock named "flexible:item" must not block FlexibleAsync's internal refresh lock.
        var userLock = await store.Lock("flexible:item", TimeSpan.FromMinutes(1)).AcquireAsync(Token).ConfigureAwait(true);
        Assert.NotNull(userLock);
        await using (userLock.ConfigureAwait(true))
        {
            now = now.AddSeconds(15);
            Task? refresh = null;
            var served = await store.FlexibleAsync(
                "item",
                fresh,
                stale,
                () => Task.FromResult(new Profile(2, "Grace")),
                restrictedOptions,
                onBackgroundRefresh: t => refresh = t).ConfigureAwait(true);
            Assert.Equal(new Profile(1, "Ada"), served);
            Assert.NotNull(refresh);
            await refresh.WaitAsync(TimeSpan.FromSeconds(10), Token).ConfigureAwait(true);
        }

        Assert.Equal(new Profile(2, "Grace"), await store.FlexibleAsync("item", fresh, stale, () => Task.FromResult(new Profile(3, "Unused")), restrictedOptions).ConfigureAwait(true));
    }

    [Fact]
    public async Task SupportsJsonTypeInfoOverloadsAcrossCacheStoreMethods()
    {
        var now = DateTimeOffset.UnixEpoch.AddHours(1);
        using var cache = new ArrayCache();
        var store = new CacheStore(cache, "app:typeinfo", () => now);
        var ttl = TimeSpan.FromMinutes(5);
        var typeInfo = (JsonTypeInfo<Profile>)JsonSerializerOptions.Default.GetTypeInfo<Profile>();

        var ada = new Profile(1, "Ada");
        var grace = new Profile(2, "Grace");

        await store.PutAsync("p1", ada, ttl, typeInfo, Token).ConfigureAwait(true);
        Assert.Equal(ada, await store.GetAsync("p1", typeInfo, Token).ConfigureAwait(true));
        Assert.False(await store.AddAsync("p1", grace, ttl, typeInfo, Token).ConfigureAwait(true));
        Assert.True(await store.AddAsync("p2", grace, ttl, typeInfo, Token).ConfigureAwait(true));
        Assert.Equal(ada, await store.PullAsync("p1", typeInfo, Token).ConfigureAwait(true));
        Assert.Null(await store.GetAsync("p1", typeInfo, Token).ConfigureAwait(true));

        var rem = await store.RememberAsync("rem", ttl, () => Task.FromResult(ada), typeInfo, Token).ConfigureAwait(true);
        Assert.Equal(ada, rem);
        var remCt = await store.RememberAsync("rem2", ttl, _ => Task.FromResult(grace), typeInfo, Token).ConfigureAwait(true);
        Assert.Equal(grace, remCt);

        var flex = await store.FlexibleAsync("flex", TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(60), () => Task.FromResult(ada), typeInfo).ConfigureAwait(true);
        Assert.Equal(ada, flex);

        await Assert.ThrowsAsync<ArgumentNullException>(() => store.GetAsync("p2", (JsonTypeInfo<Profile>)null!, Token)).ConfigureAwait(true);
        await Assert.ThrowsAsync<ArgumentNullException>(() => store.PutAsync("p2", ada, ttl, (JsonTypeInfo<Profile>)null!, Token)).ConfigureAwait(true);
    }

    [Fact]
    public async Task FlexibleRefreshDoesNotMaskFactoryExceptionWhenLockReleaseFails()
    {
        using var fixture = new Larasharp.Tests.Support.Core.Fixture();
        using var inner = new ArrayCache(fixture.Clock);
        var failRelease = false;
        var driver = new FlexibleReleaseFailingDriver(inner, () => failRelease);
        var reported = new List<Exception>();
        var config = new Larasharp.Framework.Foundation.ExceptionConfiguration();
        config.Report<Exception>((error, _) =>
        {
            reported.Add(error);
            return Task.CompletedTask;
        }).Stop();

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(fixture.Config);
        services.AddSingleton(fixture.Clock);
        services.AddSingleton<IApplicationExceptionHandler>(new Larasharp.Framework.Foundation.ExceptionHandler(config));
        services.AddKeyedSingleton<ICacheDriver>(fixture.Config.Get<CacheOptions>().Store, driver);
        var module = new CacheServiceProvider();
        module.Register(services);
        await using var provider = services.BuildServiceProvider();
        await module.BootAsync(provider, Token).ConfigureAwait(true);
        var store = provider.GetRequiredService<CacheManager>().Store();

        var fresh = TimeSpan.FromSeconds(10);
        var stale = TimeSpan.FromSeconds(60);
        Assert.Equal(1, await store.FlexibleAsync("k", fresh, stale, () => Task.FromResult(1)).ConfigureAwait(true));
        fixture.Clock.Advance(TimeSpan.FromSeconds(15));

        failRelease = true;
        Task? refresh = null;
        Assert.Equal(1, await store.FlexibleAsync<int>("k", fresh, stale, () => throw new InvalidOperationException("factory boom"),
            onBackgroundRefresh: task => refresh = task).ConfigureAwait(true));
        Assert.NotNull(refresh);
        await refresh.ConfigureAwait(true);

        var error = Assert.Single(reported);
        var failure = Assert.IsType<InvalidOperationException>(error);
        Assert.Equal("factory boom", failure.Message);
    }

    private sealed class FlexibleReleaseFailingDriver(ArrayCache inner, Func<bool> failRelease) : ICacheDriver
    {
        public StoreReach Reach => inner.Reach;

        public Task<CacheEntry?> ExecuteAsync(CacheOperation operation, CancellationToken cancellationToken = default)
        {
            if (operation.Verb == CacheVerb.Release && failRelease())
                throw new IOException("lock release boom");
            return inner.ExecuteAsync(operation, cancellationToken);
        }
    }

    private sealed class SingleTypeResolver(Type allowedType) : IJsonTypeInfoResolver
    {
        private readonly DefaultJsonTypeInfoResolver inner = new();

        public JsonTypeInfo? GetTypeInfo(Type type, JsonSerializerOptions options)
        {
            if (type != allowedType && type != typeof(int) && type != typeof(string))
                throw new NotSupportedException($"Unexpected type serialized: {type.FullName}");
            return inner.GetTypeInfo(type, options);
        }
    }

    private sealed class ObservingDriver(ArrayCache inner, Action<CacheOperation> onExecute) : ICacheDriver
    {
        public StoreReach Reach => inner.Reach;
        public Task<CacheEntry?> ExecuteAsync(CacheOperation operation, CancellationToken cancellationToken = default)
        {
            onExecute(operation);
            return inner.ExecuteAsync(operation, cancellationToken);
        }
    }

    private sealed class GatingLockDriver(ArrayCache inner, TaskCompletionSource reached, TaskCompletionSource release) : ICacheDriver
    {
        public StoreReach Reach => inner.Reach;
        public async Task<CacheEntry?> ExecuteAsync(CacheOperation operation, CancellationToken cancellationToken = default)
        {
            if (operation.Scope.StartsWith("locks:", StringComparison.Ordinal) && operation.Verb == CacheVerb.Add)
            {
                reached.TrySetResult();
                await release.Task.ConfigureAwait(false);
            }
            return await inner.ExecuteAsync(operation, cancellationToken).ConfigureAwait(false);
        }
    }

    private sealed class FaultingLockDriver(ArrayCache inner, Func<bool> failAcquire, Func<bool> failRelease) : ICacheDriver
    {
        public StoreReach Reach => inner.Reach;
        public Task<CacheEntry?> ExecuteAsync(CacheOperation operation, CancellationToken cancellationToken = default)
        {
            if (operation.Scope.StartsWith("locks:", StringComparison.Ordinal))
            {
                if (operation.Verb == CacheVerb.Add && failAcquire())
                    throw new IOException("lock acquire boom");
                if (operation.Verb == CacheVerb.Release && failRelease())
                    throw new IOException("lock release boom");
            }
            return inner.ExecuteAsync(operation, cancellationToken);
        }
    }

    private sealed record Profile(int Id, string Name);
}
