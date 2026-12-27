using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Filesystem;
using Larasharp.Framework.Queue.Workers;
using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Tests.Integration.Tenancy.Jobs;
using Larasharp.Tests.Support.Tenancy;
using System.Text;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy;

/// <summary>Seeds tenants with code that uses the services of the current scope.</summary>
[Trait("Category", "Integration")]
public sealed class TenantSeederTests
{
    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);
    private static readonly string[] Codes = ["aa", "bb"];

    private static CancellationToken Token => TenancyWorkspace.Token;

    [DatabaseTheory, EveryDatabase]
    public async Task SeederWritesOnlyToItsTenant(string driver)
    {
        using var module = new SeederModule(SeedEverythingAsync);
        await TenancyDrivers.RunAsync(driver, async app =>
        {
            await app.RunAsync("tenant:create", "aa", "--seed").ConfigureAwait(false);
            await app.RunAsync("tenant:create", "bb").ConfigureAwait(false);
            await app.RunAsync("tenant:db:seed", "--tenant=bb").ConfigureAwait(false);
            await app.UseAsync(async services =>
            {
                foreach (var code in Codes)
                    await TenancyWorkspace.InTenantAsync(services, code, scoped => HasSeedsAsync(scoped, code)).ConfigureAwait(false);
                await services.GetRequiredService<ITenancy>().RunCentralAsync(HasNoSeedsAsync).ConfigureAwait(false);
            }).ConfigureAwait(false);
        }, modules: module).ConfigureAwait(false);
    }

    [DatabaseTheory, EveryQueue]
    public async Task JobOfTheSeederWaitsUntilTheTenantIsActive(string database, string connection)
    {
        const int SeededLine = 4;
        using var module = new SeederModule(static () => ServiceScope.Services.Queue.DispatchAsync(new AddItemJob { Name = "job" }, Token));
        await TenantQueue.RunAsync(database, connection, async app =>
        {
            var writer = new StoppingWriter(SeededLine);
            await using (writer.ConfigureAwait(false))
                Assert.Equal(1, await app.Workspace.RunAsync(writer, "tenant:create", "cc", "--seed").ConfigureAwait(false));
            app.Clock.Advance(DateTimeOffset.UtcNow - app.Clock.GetUtcNow());
            for (var round = 0; round < 3; round++)
            {
                Assert.Equal(JobOutcome.Released, await app.WorkAsync().ConfigureAwait(false));
                Assert.Equal(1, await app.Queue.SizeAsync(null, null, Token).ConfigureAwait(false));
                Assert.Equal(["seeded"], await app.ItemsOfAsync("cc").ConfigureAwait(false));
                await app.AdvanceAsync(TimeSpan.FromSeconds(30)).ConfigureAwait(false);
            }

            await app.Workspace.RunAsync("tenant:create", "cc", "--seed").ConfigureAwait(false);
            await app.DrainAsync().ConfigureAwait(false);
            Assert.Equal(["job", "seeded"], await app.ItemsOfAsync("cc").ConfigureAwait(false));
            Assert.Equal(0, await app.Queue.SizeAsync(null, null, Token).ConfigureAwait(false));
        }, module).ConfigureAwait(false);
    }

    [DatabaseTheory, EveryDatabase]
    public async Task FailedSeederLeavesNoRowsAndRunsAgain(string driver)
    {
        var runs = 0;
        using var module = new SeederModule(async () =>
        {
            await AddAsync(ServiceScope.Services.Database.Connection(), "manager").ConfigureAwait(false);
            if (++runs == 1)
                throw new TimeoutException();
        });
        await TenancyDrivers.RunAsync(driver, async app =>
        {
            Assert.Equal(1, (await app.TryRunAsync("tenant:create", "aa", "--seed").ConfigureAwait(false)).ExitCode);
            await app.UseAsync(services => TenancyWorkspace.InTenantAsync(services, "aa", async scoped => Assert.Empty(await NamesAsync(scoped).ConfigureAwait(false)))).ConfigureAwait(false);
            await app.RunAsync("tenant:create", "aa", "--seed").ConfigureAwait(false);
            await app.UseAsync(services => TenancyWorkspace.InTenantAsync(services, "aa", async scoped => Assert.Equal(["manager", "seeded"], await NamesAsync(scoped).ConfigureAwait(false)))).ConfigureAwait(false);
        }, modules: module).ConfigureAwait(false);
    }

    private static async Task SeedEverythingAsync()
    {
        var services = ServiceScope.Services;
        var code = services.Provider.GetRequiredService<ITenancy>().Current?.Code ?? "none";
        await services.Cache.PutAsync("seeded", code, Hour).ConfigureAwait(false);
        using var content = new MemoryStream(Encoding.UTF8.GetBytes(code));
        await services.Storage.PutAsync("seeded.txt", content, cancellationToken: Token).ConfigureAwait(false);
        await AddAsync(services.Database.Connection(), "manager").ConfigureAwait(false);
        await services.Queue.DispatchAsync(new AddItemJob { Name = "job" }, Token).ConfigureAwait(false);
    }

    private static async Task HasSeedsAsync(IServiceProvider services, string code)
    {
        Assert.Equal(code, await services.GetRequiredService<CacheStore>().GetAsync("seeded").ConfigureAwait(false));
        Assert.Equal(code.Length, await services.GetRequiredService<StorageDisk>().SizeAsync("seeded.txt", Token).ConfigureAwait(false));
        Assert.Equal(["job", "manager", "seeded"], await NamesAsync(services).ConfigureAwait(false));
    }

    private static async Task HasNoSeedsAsync(IServiceProvider services)
    {
        Assert.Null(await services.GetRequiredService<CacheStore>().GetAsync("seeded").ConfigureAwait(false));
        Assert.False(await services.GetRequiredService<StorageDisk>().ExistsAsync("seeded.txt", Token).ConfigureAwait(false));
    }

    private static Task<int> AddAsync(IDatabaseConnection connection, string name) =>
        connection.ExecuteAsync($"insert into items (id, name) values ({name}, {name})", Token);

    private static Task<IReadOnlyList<string>> NamesAsync(IServiceProvider services) =>
        services.GetRequiredService<IDatabaseConnection>().QueryAsync($"select name from items order by name", static row => row.GetString(0), Token);
}
