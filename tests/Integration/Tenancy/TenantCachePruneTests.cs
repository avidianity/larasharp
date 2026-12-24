using Larasharp.Framework.Cache;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Tests.Support.Tenancy;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy;

[Trait("Category", "Integration")]
public sealed class TenantCachePruneTests
{
    private static readonly string[] Codes = ["aa", "bb"];

    [DatabaseTheory]
    [InlineData("cache:prune")]
    [InlineData("tenant:run aa cache:prune")]
    public Task PruneRemovesExpiredEntriesOfEveryTenantAndKeepsTheOthers(string command) => TenancyDrivers.RunAsync("pgsql", async app =>
    {
        await app.CreateTenantsAsync(Codes).ConfigureAwait(false);
        await app.UseAsync(async services =>
        {
            foreach (var code in Codes)
                await TenancyWorkspace.InTenantAsync(services, code, scoped => FillAsync(scoped.GetRequiredService<CacheStore>(), code)).ConfigureAwait(false);
            await FillAsync(services.GetRequiredService<CacheManager>().Store(), "central").ConfigureAwait(false);
            Assert.Equal(6, await CountAsync(services).ConfigureAwait(false));
        }).ConfigureAwait(false);
        await Task.Delay(TimeSpan.FromMilliseconds(100), TenancyWorkspace.Token).ConfigureAwait(false);

        await app.RunAsync(command.Split(' ')).ConfigureAwait(false);

        await app.UseAsync(async services =>
        {
            Assert.Equal(3, await CountAsync(services).ConfigureAwait(false));
            foreach (var code in Codes)
                await TenancyWorkspace.InTenantAsync(services, code, async scoped =>
                    Assert.Equal(code, await scoped.GetRequiredService<CacheStore>().GetAsync("live").ConfigureAwait(false))).ConfigureAwait(false);
            Assert.Equal("central", await services.GetRequiredService<CacheManager>().Store().GetAsync("live").ConfigureAwait(false));
        }).ConfigureAwait(false);
    }, "CACHE_STORE=database");

    private static async Task FillAsync(CacheStore cache, string value)
    {
        await cache.AddAsync("live", value, TimeSpan.FromHours(1)).ConfigureAwait(false);
        await cache.AddAsync("dead", value, TimeSpan.FromMilliseconds(1)).ConfigureAwait(false);
    }

    private static Task<long> CountAsync(IServiceProvider services) => services.GetRequiredService<IDatabaseManager>().CentralConnection()
        .ScalarAsync<long>(SqlQuery.Raw("select count(*) from framework.cache_entries where key in ('live', 'dead')"), TenancyWorkspace.Token);
}
