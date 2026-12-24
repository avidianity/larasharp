using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Queue.Contracts;
using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Framework.Tenancy.Exceptions;
using Larasharp.Tests.Support.Tenancy;
using Npgsql;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy;

/// <summary>Asks the database manager for a connection when the central database has a table of the same name.</summary>
[Trait("Category", "Integration")]
public sealed class TenantDatabaseManagerTests
{
    private static readonly string[] Codes = ["aa", "bb"];

    private static CancellationToken Token => TenancyWorkspace.Token;

    [DatabaseTheory, EveryDatabase]
    public Task ConnectionWithoutANameIsTheOneOfTheTenant(string driver) => RunAsync(driver, async services =>
    {
        var manager = services.GetRequiredService<IDatabaseManager>();
        foreach (var code in Codes)
        {
            await TenancyWorkspace.InTenantAsync(services, code, async scoped =>
            {
                await AddAsync(manager.Connection(), code).ConfigureAwait(false);
                Assert.Same(scoped.GetRequiredService<IDatabaseConnection>(), manager.Connection());
                Assert.Same(manager.Connection(), ServiceScope.Services.Database.Connection());
                Assert.Same(manager.Connection(), scoped.GetRequiredService<DatabaseManager>().Connection(" "));
            }).ConfigureAwait(false);
        }

        foreach (var code in Codes)
            await TenancyWorkspace.InTenantAsync(services, code, async _ => Assert.Equal([code], await NamesAsync(manager.Connection()).ConfigureAwait(false))).ConfigureAwait(false);
        await services.GetRequiredService<ITenancy>().RunCentralAsync(async _ => Assert.Equal(["central"], await NamesAsync(manager.Connection()).ConfigureAwait(false))).ConfigureAwait(false);
        Assert.Equal(["central"], await NamesAsync(manager.Connection()).ConfigureAwait(false));
    });

    [DatabaseTheory, EveryDatabase]
    public Task CentralAndNamedConnectionsStayWhatTheyAre(string driver) => RunAsync(driver, services => TenancyWorkspace.InTenantAsync(services, "aa", async scoped =>
    {
        var manager = scoped.GetRequiredService<IDatabaseManager>();
        await AddAsync(manager.Connection(), "aa").ConfigureAwait(false);
        Assert.Equal(["central"], await NamesAsync(manager.CentralConnection()).ConfigureAwait(false));
        Assert.Same(manager.CentralConnection(), manager.Connection(manager.CentralConnection().Name));
        Assert.Equal(["central"], await NamesAsync(scoped.GetRequiredService<ICentralDatabase>().Connection).ConfigureAwait(false));
        if (driver == "pgsql")
            Assert.Same(manager.CentralConnection().WriteSource, scoped.GetRequiredService<NpgsqlDataSource>());
        Assert.Throws<KeyNotFoundException>(() => manager.Connection("missing"));
    }));

    [DatabaseTheory, EveryDatabase]
    public Task TransactionOfTheManagerIsTheOneOfTheScope(string driver) => RunAsync(driver, services => TenancyWorkspace.InTenantAsync(services, "aa", async scoped =>
    {
        var manager = scoped.GetRequiredService<IDatabaseManager>();
        await Assert.ThrowsAsync<TimeoutException>(() => manager.Connection().TransactionAsync(async _ =>
        {
            await AddAsync(scoped.GetRequiredService<IDatabaseConnection>(), "lost").ConfigureAwait(false);
            await AddAsync(manager.Connection(), "lost too").ConfigureAwait(false);
            throw new TimeoutException();
        }, cancellationToken: Token)).ConfigureAwait(false);
        Assert.Empty(await NamesAsync(manager.Connection()).ConfigureAwait(false));
    }));

    [Fact]
    public Task ConnectionThatCannotBelongToTheTenantIsRefused() => RunAsync("sqlite", async services =>
    {
        var manager = services.GetRequiredService<IDatabaseManager>();
        var ended = new TaskCompletionSource();
        Task<InvalidOperationException>? late = null;
        await TenancyWorkspace.InTenantAsync(services, "aa", async _ =>
        {
            late = LateAsync();
            var captured = manager.Connection();
            await TenancyWorkspace.InTenantAsync(services, "bb", async _ =>
            {
                await Assert.ThrowsAsync<TenantScopeMismatchException>(() => NamesAsync(captured)).ConfigureAwait(false);
                Assert.Empty(await NamesAsync(manager.Connection()).ConfigureAwait(false));
            }).ConfigureAwait(false);
        }).ConfigureAwait(false);
        ended.SetResult();
        Assert.Contains("no active service scope", (await late!.ConfigureAwait(false)).Message, StringComparison.Ordinal);

        async Task<InvalidOperationException> LateAsync()
        {
            await ended.Task.ConfigureAwait(false);
            Assert.Equal("aa", services.GetRequiredService<ITenancy>().Current!.Code);
            return Assert.Throws<NoTenantConnectionException>(() => manager.Connection());
        }
    });

    [Fact]
    public Task ConnectionIsRefusedInTheScopeOfAnotherTenant() => RunAsync("sqlite", services => TenancyWorkspace.InTenantAsync(services, "aa", async _ =>
    {
        var manager = services.GetRequiredService<IDatabaseManager>();
        var other = await services.GetRequiredService<ITenantStore>().FindByCodeAsync("bb", Token).ConfigureAwait(false);
        await services.GetRequiredService<IJobIsolation>().RunAsync(other!.Id.ToString("D"), _ =>
        {
            Assert.Contains("'bb'", Assert.Throws<NoTenantConnectionException>(() => manager.Connection()).Message, StringComparison.Ordinal);
            return Task.CompletedTask;
        }, Token).ConfigureAwait(false);
    }));

    private static Task RunAsync(string driver, Func<IServiceProvider, Task> test) => TenancyDrivers.RunAsync(driver, async app =>
    {
        await app.CreateTenantsAsync("aa", "bb").ConfigureAwait(false);
        await app.UseAsync(async services =>
        {
            var central = services.GetRequiredService<IDatabaseManager>().CentralConnection();
            await central.ExecuteAsync(SqlQuery.Raw("create table items (id text primary key, name text not null)"), Token).ConfigureAwait(false);
            await AddAsync(central, "central").ConfigureAwait(false);
            await test(services).ConfigureAwait(false);
        }).ConfigureAwait(false);
    });

    private static Task<int> AddAsync(IDatabaseConnection connection, string name) =>
        connection.ExecuteAsync($"insert into items (id, name) values ({name}, {name})", Token);

    private static Task<IReadOnlyList<string>> NamesAsync(IDatabaseConnection connection) =>
        connection.QueryAsync($"select name from items order by name", static row => row.GetString(0), Token);
}
