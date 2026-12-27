using Larasharp.Tests.Integration.Tenancy;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Drivers;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Support;
using Larasharp.Tests.Support.Database;
using StackExchange.Redis;
using Xunit;

namespace Larasharp.Tests.Integration.Cache;

public sealed class CacheAtomicTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public Task ProcessStore()
    {
        var store = new Framework.Foundation.MemoryAtomicStore(TimeProvider.System);
        return VerifyAsync(_ => store, sharedClock: true);
    }

    [Fact]
    public async Task LocalCache()
    {
        using var driver = new ArrayCache();
        await VerifyAsync(time => new CacheAtomicStore(driver, time, "test"));
    }

    [Fact]
    public async Task FileCache()
    {
        var dir = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(dir.FullName, "app.sqlite");
            var manager = CacheContractTests.FileDatabase(path);
            await using var lifetime = manager.ConfigureAwait(true);
            var files = CentralPostgres.CreateFiles(manager);
            await using var close = files.ConfigureAwait(true);
            var driver = new DatabaseCache(files);
            await VerifyAsync(time => new CacheAtomicStore(driver, time, "test"));
        }
        finally
        {
            dir.Delete(true);
        }
    }

    [DatabaseFact]
    public Task SharedDatabase() => TemplateDatabase.RunAsync(Environment.GetEnvironmentVariable("TEST_DATABASE_URL")!, async url =>
    {
        var central = new CentralPostgres(url);
        await using var lifetime = central.ConfigureAwait(true);
        var driver = new DatabaseCache(central.Files);
        await VerifyAsync(time => new CacheAtomicStore(driver, time, "test")).ConfigureAwait(true);
        using var query = central.Source.CreateCommand("select count(*) from framework.cache_locks where scope = 'locks::atomic:test'");
        Assert.Equal(1L, await query.ExecuteScalarAsync(Token).ConfigureAwait(true));
    }, Token);

    [Fact(Skip = "Requires disposable service", SkipUnless = nameof(CacheTests.RedisEnabled), SkipType = typeof(CacheTests))]
    public async Task SharedRedis()
    {
        using var connection = await ConnectionMultiplexer.ConnectAsync(Environment.GetEnvironmentVariable("DRIVER_REDIS")!);
        var driver = new RedisCache(connection.GetDatabase());
        var scope = Guid.NewGuid().ToString("N");
        await VerifyAsync(time => new Larasharp.Framework.Redis.RedisScriptStore(() => connection.GetDatabase(), time, scope + "-direct"));
        await VerifyAsync(time => new CacheAtomicStore(driver, time, scope));
        var direct = new Larasharp.Framework.Redis.RedisScriptStore(() => connection.GetDatabase(), TimeProvider.System, scope);
        var cache = new CacheAtomicStore(driver, TimeProvider.System, scope);
        Assert.True(await direct.LockAsync("shared", "owner", TimeSpan.FromMinutes(1), Token));
        Assert.False(await cache.LockAsync("shared", "other", TimeSpan.FromMinutes(1), Token));
        await cache.UnlockAsync("shared", "owner", Token);
        Assert.True(await direct.LockAsync("shared", "other", TimeSpan.FromMinutes(1), Token));
        await direct.UnlockAsync("shared", "other", Token);
    }

    internal static async Task VerifyAsync(Func<TimeProvider, IAtomicStore> create, bool sharedClock = false)
    {
        var fast = new Clock();
        var slow = new Clock();
        if (!sharedClock)
        {
            fast.Freeze(DateTimeOffset.UtcNow.AddSeconds(5));
            slow.Freeze(fast.GetUtcNow().AddSeconds(-10));
        }
        var left = create(fast);
        var right = create(slow);
        var ttl = TimeSpan.FromSeconds(4);
        var owners = await Task.WhenAll(Enumerable.Range(0, 50).Select(i =>
            (i % 2 == 0 ? left : right).LockAsync("job", Guid.NewGuid().ToString("N"), ttl, Token))).ConfigureAwait(true);
        Assert.Single(owners, won => won);
        await right.UnlockAsync("job", "foreign", Token).ConfigureAwait(true);
        Assert.False(await left.LockAsync("job", "again", ttl, Token).ConfigureAwait(true));
        await left.ForgetAsync("job", Token).ConfigureAwait(true);
        Assert.True(await left.LockAsync("job", "holder", ttl, Token).ConfigureAwait(true));
        await right.UnlockAsync("job", "holder", Token).ConfigureAwait(true);
        Assert.True(await right.LockAsync("job", "new", ttl, Token).ConfigureAwait(true));
        var count = await left.IncrementAsync("rate", ttl, Token).ConfigureAwait(true);
        Assert.Equal(1, count.Value);
        Assert.Equal(2, (await right.IncrementAsync("rate", ttl, Token).ConfigureAwait(true)).Value);
        Assert.Equal(3, (await left.IncrementAsync("rate", ttl, Token).ConfigureAwait(true)).Value);
        var read = await right.ReadCountAsync("rate", Token).ConfigureAwait(true);
        Assert.NotNull(read);
        Assert.Equal(3, read.Value);
        Assert.InRange(count.ResetAt - fast.GetUtcNow(), TimeSpan.FromSeconds(1), ttl);
        Assert.InRange(read.ResetAt - slow.GetUtcNow(), TimeSpan.FromSeconds(1), ttl);
        await right.SetAsync("rate", long.MaxValue, ttl, Token).ConfigureAwait(true);
        Assert.Equal(long.MaxValue, await left.GetAsync("rate", Token).ConfigureAwait(true));
        await left.ForgetAsync("rate", Token).ConfigureAwait(true);
        Assert.Null(await right.ReadCountAsync("rate", Token).ConfigureAwait(true));
        await right.PruneAsync(Token).ConfigureAwait(true);
    }
}
