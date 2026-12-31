using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Cache.Drivers;
using Larasharp.Framework.Filesystem;
using Larasharp.Framework.Filesystem.Contracts;
using Larasharp.Framework.Filesystem.Drivers;
using Larasharp.Framework.Support;
using Larasharp.Framework.Testing;
using Larasharp.Tests.Unit.Events;
using System.Text;
using Xunit;

namespace Larasharp.Tests.Unit.Testing;

public sealed class DriverFakeTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task CacheAssertionsRetainWriteHistoryAfterRemoval()
    {
        using var fake = new CacheFake();
        var store = new CacheStore(fake, "test", () => DateTimeOffset.UnixEpoch);
        fake.AssertNothingPut();
        fake.AssertNotPut("id");
        fake.AssertNotForgotten("id");
        fake.AssertNotAdded("id");
        Assert.Throws<InvalidOperationException>(() => fake.AssertPut("id"));
        Assert.Throws<InvalidOperationException>(() => fake.AssertIncremented("id"));
        Assert.Throws<InvalidOperationException>(() => fake.AssertLocked("id"));
        Assert.Throws<InvalidOperationException>(fake.AssertCleared);

        await store.PutAsync("id", "value", TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken);
        Assert.Throws<InvalidOperationException>(fake.AssertNothingPut);
        Assert.Throws<InvalidOperationException>(() => fake.AssertNotPut("id"));
        Assert.Throws<InvalidOperationException>(() => fake.AssertForgotten("id"));
        Assert.Throws<InvalidOperationException>(() => fake.AssertPut("id", "different"));
        Assert.Throws<InvalidOperationException>(() => fake.AssertPutTimes("id", 2));

        Assert.True(await store.ForgetAsync("id", TestContext.Current.CancellationToken));
        Assert.Null(await store.GetAsync("id", TestContext.Current.CancellationToken));
        fake.AssertPut("id");
        fake.AssertPut("id", "value");
        fake.AssertPutTimes("id", 1);
        fake.AssertForgotten("id");
        Assert.Throws<InvalidOperationException>(() => fake.AssertNotForgotten("id"));
        Assert.Equal(3, fake.Operations.Count);
    }

    [Fact]
    public async Task CacheRecordsAddIncrementClearLocksAndScopesAccurately()
    {
        using var fake = new CacheFake();
        var root = new CacheStore(fake, "app:testing", () => DateTimeOffset.UnixEpoch);
        var billing = root.Scoped("billing");
        var eu = billing.Scoped("eu");

        // Reads and locks do not count as data writes.
        Assert.Null(await root.GetAsync("missing", TestContext.Current.CancellationToken));
        var owner = await root.AcquireAsync("job-lock", TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.NotNull(owner);
        Assert.False(await root.ReleaseAsync("job-lock", "wrong-owner", TestContext.Current.CancellationToken));
        fake.AssertLocked("job-lock");
        Assert.Throws<InvalidOperationException>(() => fake.AssertLockReleased("job-lock"));
        Assert.True(await root.ReleaseAsync("job-lock", owner, TestContext.Current.CancellationToken));
        fake.AssertLockReleased("job-lock");
        fake.AssertNothingPut();
        fake.AssertNotAdded("job-lock");

        // AddAsync records only when the key was actually added.
        Assert.True(await billing.AddAsync("once", "first", TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken));
        Assert.False(await billing.AddAsync("once", "second", TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken));
        fake.AssertAdded("once");
        fake.AssertAdded("once", "first");
        Assert.Throws<InvalidOperationException>(() => fake.AssertAdded("once", "second"));
        Assert.Throws<InvalidOperationException>(() => fake.AssertNotAdded("once"));
        Assert.Throws<InvalidOperationException>(fake.AssertNothingPut);
        fake.Scoped("billing").AssertAdded("once", "first");
        fake.Scoped("other").AssertNotAdded("once");
        fake.Scoped("other").AssertNothingPut();

        // IncrementAsync records updated counter values.
        Assert.Equal(1, await eu.IncrementAsync("hits", TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken));
        Assert.Equal(2, await eu.IncrementAsync("hits", TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken));
        fake.AssertIncremented("hits");
        fake.AssertIncremented("hits", 1);
        fake.AssertIncremented("hits", 2);
        Assert.Throws<InvalidOperationException>(() => fake.AssertIncremented("hits", 3));
        fake.Scoped("billing").Scoped("eu").AssertIncremented("hits", 2);
        Assert.Throws<InvalidOperationException>(() => fake.Scoped("billing").AssertIncremented("hits"));

        // ClearAsync is scope-aware.
        Assert.Throws<InvalidOperationException>(() => fake.Scoped("billing").AssertCleared());
        await billing.ClearAsync(TestContext.Current.CancellationToken);
        fake.AssertCleared();
        fake.Scoped("billing").AssertCleared();
        Assert.Throws<InvalidOperationException>(() => fake.Scoped("billing").Scoped("eu").AssertCleared());

        Assert.Throws<ArgumentException>(() => fake.Scoped("   "));
        Assert.Throws<ArgumentNullException>(() => fake.AssertPut("id", null!));
        fake.Scoped("billing").Dispose();
        Assert.Equal(3, await eu.IncrementAsync("hits", TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task CacheRegisterReplacesAllOrSingleNamedStoreInDi()
    {
        Assert.Throws<ArgumentNullException>(() => CacheFake.Register(null!));
        Assert.Throws<ArgumentException>(() => CacheFake.Register(new ServiceCollection(), " "));

        var allServices = CreateDriverServices("CACHE_STORE=redis");
        allServices.AddCacheDriver<NullCache>("custom");
        using var allFake = CacheFake.Register(allServices);
        await using (var root = allServices.BuildServiceProvider(validateScopes: true))
        {
            await new CacheServiceProvider().BootAsync(root, Token);
            using var scope = root.CreateScope();
            var defaultStore = scope.ServiceProvider.GetRequiredService<CacheStore>();
            var manager = scope.ServiceProvider.GetRequiredService<CacheManager>();
            await defaultStore.PutAsync("default-key", "v1", TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken);
            await manager.Store("custom").PutAsync("custom-key", "v2", TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken);
            Assert.Same(allFake, root.GetRequiredKeyedService<ICacheDriver>("redis"));
            Assert.Same(allFake, root.GetRequiredKeyedService<ICacheDriver>("database"));
            Assert.Same(allFake, root.GetRequiredKeyedService<ICacheDriver>("custom"));
            allFake.AssertPut("default-key", "v1");
            allFake.AssertPut("custom-key", "v2");
        }

        await RunSingleDriverAsync("CACHE_STORE=array", services => CacheFake.Register(services, "redis"),
            async (root, scope, redisFake) =>
            {
                Assert.IsType<ArrayCache>(root.GetRequiredKeyedService<ICacheDriver>("array"));
                Assert.Same(redisFake, root.GetRequiredKeyedService<ICacheDriver>("redis"));
                await scope.ServiceProvider.GetRequiredService<CacheManager>().Store("redis").PutAsync("k", "v", TimeSpan.FromMinutes(1)).ConfigureAwait(true);
                redisFake.AssertPut("k", "v");
            });
    }

    [Fact]
    public async Task FilesystemAssertionsReflectCurrentStateContentVisibilityAndDirectories()
    {
        var fake = new FilesystemFake();
        var disk = new StorageDisk(fake, new Uri("https://example.org/"), new byte[32], () => DateTimeOffset.UnixEpoch);
        fake.AssertEmpty();
        fake.AssertCount(0);
        fake.AssertDirectoryEmpty("reports");

        using (var privateContent = new MemoryStream(Encoding.UTF8.GetBytes("secret")))
            await disk.PutAsync("reports/q1.txt", privateContent, Visibility.Private, Token);
        using (var publicContent = new MemoryStream([1, 2, 3]))
            await disk.PutAsync("public/logo.bin", publicContent, Visibility.Public, Token);

        Assert.Equal(["public/logo.bin", "reports/q1.txt"], fake.Files);
        fake.AssertCount(2);
        Assert.Throws<InvalidOperationException>(fake.AssertEmpty);
        Assert.Throws<InvalidOperationException>(() => fake.AssertCount(1));
        Assert.Throws<InvalidOperationException>(() => fake.AssertDirectoryEmpty("reports"));
        Assert.Throws<InvalidOperationException>(() => fake.AssertDirectoryEmpty("reports/"));
        fake.AssertDirectoryEmpty("reports2");

        await fake.AssertExistsAsync("reports/q1.txt", Token);
        await fake.AssertExistsAsync("reports/q1.txt", "secret", Token);
        await fake.AssertExistsAsync("public/logo.bin", [1, 2, 3], Token);
        await fake.AssertVisibilityAsync("reports/q1.txt", Visibility.Private, Token);
        await fake.AssertVisibilityAsync("public/logo.bin", Visibility.Public, Token);
        Assert.Equal(2, fake.History.Count);
        await fake.AssertMissingAsync("missing.txt", Token);
        Assert.Equal(2, fake.History.Count);
        Assert.Null(await disk.OpenUrlAsync(disk.Url("reports/q1.txt"), Token));

        await Assert.ThrowsAsync<InvalidOperationException>(() => fake.AssertMissingAsync("reports/q1.txt", Token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => fake.AssertExistsAsync("reports/q1.txt", "other", Token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => fake.AssertExistsAsync("missing.txt", "secret", Token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => fake.AssertVisibilityAsync("reports/q1.txt", Visibility.Public, Token));
        await Assert.ThrowsAsync<InvalidOperationException>(() => fake.AssertVisibilityAsync("missing.txt", Visibility.Private, Token));

        Assert.True(await disk.DeleteAsync("reports/q1.txt", Token));
        await fake.AssertMissingAsync("reports/q1.txt", Token);
        fake.AssertDirectoryEmpty("reports");
        await Assert.ThrowsAsync<InvalidOperationException>(() => fake.AssertExistsAsync("reports/q1.txt", Token));
    }

    [Fact]
    public async Task FilesystemRegisterReplacesAllOrSingleNamedDiskInDi()
    {
        var allServices = CreateDriverServices("FILESYSTEM_DISK=azure\nAZURE_STORAGE_CONNECTION=UseDevelopmentStorage=true\nAZURE_STORAGE_CONTAINER=uploads");
        var allFake = FilesystemFake.Register(allServices);
        await using (var root = allServices.BuildServiceProvider(validateScopes: true))
        {
            await new FilesystemServiceProvider().BootAsync(root, Token);
            using var scope = root.CreateScope();
            var disk = scope.ServiceProvider.GetRequiredService<StorageDisk>();
            using var content = new MemoryStream(Encoding.UTF8.GetBytes("hello"));
            await disk.PutAsync("notes/a.txt", content, Visibility.Public, Token);
            await allFake.AssertExistsAsync("notes/a.txt", "hello", Token);
            Assert.Same(allFake, root.GetRequiredKeyedService<IFilesystemDriver>("azure"));
            Assert.Same(allFake, root.GetRequiredKeyedService<IFilesystemDriver>("local"));
        }

        await RunSingleDriverAsync("FILESYSTEM_DISK=array", services => FilesystemFake.Register(services, "uploads"),
            async (root, scope, uploadsFake) =>
            {
                Assert.IsType<MemoryStorage>(root.GetRequiredKeyedService<IFilesystemDriver>("array"));
                Assert.Same(uploadsFake, root.GetRequiredKeyedService<IFilesystemDriver>("uploads"));
                var disk = scope.ServiceProvider.GetRequiredService<FilesystemManager>().Disk("uploads");
                using var content = new MemoryStream(Encoding.UTF8.GetBytes("pic"));
                await disk.PutAsync("avatar.png", content, Visibility.Private, Token).ConfigureAwait(true);
                await uploadsFake.AssertExistsAsync("avatar.png", "pic", Token).ConfigureAwait(true);
            });
    }

    private static async Task RunSingleDriverAsync<TFake>(
        string config,
        Func<ServiceCollection, TFake> register,
        Func<ServiceProvider, IServiceScope, TFake, Task> verify)
    {
        var services = CreateDriverServices(config);
        var fake = register(services);
        using var owned = fake as IDisposable;
        var root = services.BuildServiceProvider(validateScopes: true);
        await using (root.ConfigureAwait(true))
        {
            using var scope = root.CreateScope();
            await verify(root, scope, fake).ConfigureAwait(true);
        }
    }

    private static ServiceCollection CreateDriverServices(string extra)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(new Clock());
        services.AddSingleton(EventDeferralTests.LocalOptions(extra));
        new CacheServiceProvider().Register(services);
        new DatabaseCacheServiceProvider().Register(services);
        new RedisCacheServiceProvider().Register(services);
        new FilesystemServiceProvider().Register(services);
        new AzureFilesystemServiceProvider().Register(services);
        return services;
    }
}
