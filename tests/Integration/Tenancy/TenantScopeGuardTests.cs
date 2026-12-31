using Larasharp.Framework.Cache;
using Larasharp.Framework.Filesystem;
using Larasharp.Framework.Foundation.Exceptions;
using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Tests.Support.Tenancy;
using System.Text;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy;

/// <summary>Uses objects of one tenant while another tenant, or no tenant, is current.</summary>
public sealed class TenantScopeGuardTests
{
    private static readonly TimeSpan Ttl = TimeSpan.FromMinutes(5);

    private static CancellationToken Token => TenancyWorkspace.Token;

    [Fact]
    public Task CacheStoreRefusesWorkForAnotherTenant() => InBothAsync(async (stores, _, second, services) =>
    {
        await RefusesAsync(stores).ConfigureAwait(false);
        await services.GetRequiredService<ITenancy>().RunCentralAsync(_ => RefusesAsync(stores)).ConfigureAwait(false);
        Assert.Null(await second.GetRequiredService<CacheStore>().GetAsync("total").ConfigureAwait(false));
    });

    [Fact]
    public Task CentralCacheStoreRefusesWorkForATenant() => InBothAsync(async (_, _, _, services) =>
        await RefusesAsync(await services.GetRequiredService<ITenancy>().RunCentralAsync(static central => Task.FromResult(new[] { central.GetRequiredService<CacheStore>() })).ConfigureAwait(false)).ConfigureAwait(false));

    [Fact]
    public Task LockIsAcquiredOnlyInItsTenantAndReleasedAnywhere() => TenancyDrivers.RunAsync("sqlite", async app =>
    {
        await app.CreateTenantsAsync("aa", "bb").ConfigureAwait(false);
        await app.UseAsync(services => TenancyWorkspace.InTenantAsync(services, "aa", async first =>
        {
            var store = first.GetRequiredService<CacheStore>();
            var held = await store.Lock("report", Ttl).AcquireAsync().ConfigureAwait(false);
            await TenancyWorkspace.InTenantAsync(services, "bb", async _ =>
            {
                await Assert.ThrowsAsync<IsolationScopeMismatchException>(() => store.Lock("other", Ttl).AcquireAsync(TestContext.Current.CancellationToken)).ConfigureAwait(false);
                await Assert.ThrowsAsync<IsolationScopeMismatchException>(() => store.Lock("other", Ttl).BlockAsync(Ttl, cancellationToken: Token)).ConfigureAwait(false);
                Assert.True(await held!.ReleaseAsync().ConfigureAwait(false));
            }).ConfigureAwait(false);
            var again = await store.Lock("report", Ttl).AcquireAsync().ConfigureAwait(false);
            await using (again!.ConfigureAwait(false))
                Assert.NotNull(again);
        })).ConfigureAwait(false);
    });

    [Fact]
    public Task StorageDiskRefusesWorkForAnotherTenant() => InBothAsync(async (_, disks, second, services) =>
    {
        foreach (var disk in disks)
        {
            await RefusesAsync(disk).ConfigureAwait(false);
            await services.GetRequiredService<ITenancy>().RunCentralAsync(_ => RefusesAsync(disk)).ConfigureAwait(false);
        }

        Assert.False(await second.GetRequiredService<StorageDisk>().ExistsAsync("total.txt", Token).ConfigureAwait(false));
    });

    /// <summary>Resolves cache stores and disks in tenant aa, and uses them while tenant bb is current.</summary>
    private static Task InBothAsync(Func<CacheStore[], StorageDisk[], IServiceProvider, IServiceProvider, Task> test) => TenancyDrivers.RunAsync("sqlite", async app =>
    {
        await app.CreateTenantsAsync("aa", "bb").ConfigureAwait(false);
        await app.UseAsync(services => TenancyWorkspace.InTenantAsync(services, "aa", async first =>
        {
            var store = first.GetRequiredService<CacheStore>();
            var disk = first.GetRequiredService<StorageDisk>();
            CacheStore[] stores = [store, store.Scoped("reports"), first.GetRequiredService<CacheManager>().Store("array")];
            StorageDisk[] disks = [disk, first.GetRequiredService<FilesystemManager>().Disk("array")];
            await store.PutAsync("total", "total of aa", Ttl).ConfigureAwait(false);
            using var content = new MemoryStream(Encoding.UTF8.GetBytes("total of aa"));
            await disk.PutAsync("total.txt", content, cancellationToken: Token).ConfigureAwait(false);
            await TenancyWorkspace.InTenantAsync(services, "bb", second => test(stores, disks, second, services)).ConfigureAwait(false);
            Assert.Equal("total of aa", await store.GetAsync("total").ConfigureAwait(false));
            Assert.True(await disk.ExistsAsync("total.txt", Token).ConfigureAwait(false));
        })).ConfigureAwait(false);
    });

    private static async Task RefusesAsync(CacheStore[] stores)
    {
        foreach (var store in stores)
        {
            Func<Task>[] uses =
            [
                () => store.GetAsync("total"),
                () => store.PutAsync("total", "x", Ttl),
                () => store.ForgetAsync("total"),
                () => store.IncrementAsync("count", Ttl),
                () => store.ClearAsync(),
                () => store.AcquireAsync("report", Ttl),
                () => store.RememberAsync("total", Ttl, static () => Task.FromResult("x"), Token),
                () => store.FlexibleAsync("total", Ttl, Ttl * 2, static () => Task.FromResult("x")),
                () => store.FlexibleAsync("total", Ttl, Ttl * 2, static (IServiceProvider _) => Task.FromResult("x")),
            ];
            foreach (var use in uses)
                Assert.Contains("cache store", (await Assert.ThrowsAsync<IsolationScopeMismatchException>(use).ConfigureAwait(false)).Message, StringComparison.Ordinal);
        }
    }

    private static async Task RefusesAsync(StorageDisk disk)
    {
        Func<Task>[] uses =
        [
            () => disk.GetAsync("total.txt", Token),
            () => disk.PutAsync("total.txt", Stream.Null, cancellationToken: Token),
            () => disk.SizeAsync("total.txt", Token),
            () => disk.CopyAsync("total.txt", "copy.txt", Token),
            () => disk.MoveAsync("total.txt", "copy.txt", Token),
            () => disk.ExistsAsync("total.txt", Token),
            () => disk.DeleteAsync("total.txt", Token),
            () => disk.OpenUrlAsync(new Uri("https://admin.example.com/files/total.txt"), Token),
            () => Task.FromResult(disk.Url("total.txt")),
            () => Task.FromResult(disk.TemporaryUrl("total.txt", Ttl)),
            () => Task.FromResult(disk.DirectTemporaryUrl("total.txt", Ttl)),
        ];
        foreach (var use in uses)
            Assert.Contains("storage disk", (await Assert.ThrowsAsync<IsolationScopeMismatchException>(use).ConfigureAwait(false)).Message, StringComparison.Ordinal);
    }
}
