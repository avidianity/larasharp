using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Tenancy;
using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Framework.Tenancy.Databases;
using Larasharp.Framework.Tenancy.Exceptions;
using Larasharp.Tests.Integration.Database;
using Larasharp.Tests.Support.Tenancy;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy;

[Trait("Category", "Integration")]
public sealed class TenantConnectionTests
{
    private static readonly string[] Codes = ["aa", "bb"];

    private static CancellationToken Token => TenancyWorkspace.Token;

    [Theory(SkipUnless = nameof(DatabaseTests.Configured), SkipType = typeof(DatabaseTests), Skip = TenancyDrivers.Skip)]
    [InlineData("pgsql")]
    [InlineData("sqlite")]
    public Task TenantsNeverSeeTheRowsOfEachOther(string driver) => TenancyDrivers.RunAsync(driver, async app =>
    {
        await app.CreateTenantsAsync("aa", "bb").ConfigureAwait(false);
        await app.UseAsync(async services =>
        {
            foreach (var code in Codes)
                await TenancyWorkspace.InTenantAsync(services, code, scoped => AddAsync(scoped, "same", code)).ConfigureAwait(false);
            foreach (var code in Codes)
                await TenancyWorkspace.InTenantAsync(services, code, async scoped => Assert.Equal([code], await NamesAsync(scoped).ConfigureAwait(false))).ConfigureAwait(false);

            var central = services.GetRequiredService<IDatabaseManager>().Connection();
            await Assert.ThrowsAnyAsync<System.Data.Common.DbException>(() => central.QueryAsync(SqlQuery.Raw("select name from items"), static row => row.GetString(0), Token)).ConfigureAwait(false);
            await services.GetRequiredService<ITenancy>().RunCentralAsync(async scoped =>
            {
                Assert.Throws<NoCurrentTenantException>(() => scoped.GetRequiredService<IDatabaseConnection>());
                Assert.Equal(2, await scoped.GetRequiredService<ICentralDatabase>().Connection.ScalarAsync<long>(SqlQuery.Raw($"select count(*) from {TenantsTable(driver)}"), Token).ConfigureAwait(false));
            }).ConfigureAwait(false);
        }).ConfigureAwait(false);
    });

    [Theory(SkipUnless = nameof(DatabaseTests.Configured), SkipType = typeof(DatabaseTests), Skip = TenancyDrivers.Skip)]
    [InlineData("pgsql")]
    [InlineData("sqlite")]
    public Task ConnectionRefusesWorkForAnotherTenant(string driver) => TenancyDrivers.RunAsync(driver, async app =>
    {
        await app.CreateTenantsAsync("aa", "bb").ConfigureAwait(false);
        await app.UseAsync(services => TenancyWorkspace.InTenantAsync(services, "aa", async first =>
        {
            var connection = first.GetRequiredService<IDatabaseConnection>();
            await AddAsync(first, "1", "aa").ConfigureAwait(false);
            await TenancyWorkspace.InTenantAsync(services, "bb", async second =>
            {
                await RefusesEverythingAsync(connection).ConfigureAwait(false);
                await RefusesEverythingAsync(connection.OnWrite()).ConfigureAwait(false);
                Assert.Empty(await NamesAsync(second).ConfigureAwait(false));
                Assert.Equal(1, await first.GetRequiredService<ICentralDatabase>().Connection.ScalarAsync<long>(SqlQuery.Raw($"select count(*) from {TenantsTable(driver)} where code = 'aa'"), Token).ConfigureAwait(false));
            }).ConfigureAwait(false);
            await services.GetRequiredService<ITenancy>().RunCentralAsync(_ => RefusesEverythingAsync(connection)).ConfigureAwait(false);
            Assert.Equal(["aa"], await NamesAsync(first).ConfigureAwait(false));
        })).ConfigureAwait(false);
    });

    [Theory(SkipUnless = nameof(DatabaseTests.Configured), SkipType = typeof(DatabaseTests), Skip = TenancyDrivers.Skip)]
    [InlineData("pgsql")]
    [InlineData("sqlite")]
    public Task TransactionBelongsToTheTenantThatOpenedIt(string driver) => TenancyDrivers.RunAsync(driver, async app =>
    {
        await app.CreateTenantsAsync("aa", "bb").ConfigureAwait(false);
        await app.UseAsync(services => TenancyWorkspace.InTenantAsync(services, "aa", async first =>
        {
            await Assert.ThrowsAsync<TimeoutException>(() => first.GetRequiredService<IDatabaseConnection>().TransactionAsync(async _ =>
            {
                await AddAsync(first, "1", "aa").ConfigureAwait(false);
                await TenancyWorkspace.InTenantAsync(services, "bb", second => AddAsync(second, "1", "bb")).ConfigureAwait(false);
                throw new TimeoutException();
            }, cancellationToken: Token)).ConfigureAwait(false);
            Assert.Empty(await NamesAsync(first).ConfigureAwait(false));
            await TenancyWorkspace.InTenantAsync(services, "bb", async second => Assert.Equal(["bb"], await NamesAsync(second).ConfigureAwait(false))).ConfigureAwait(false);
        })).ConfigureAwait(false);
    });

    [Theory(SkipUnless = nameof(DatabaseTests.Configured), SkipType = typeof(DatabaseTests), Skip = TenancyDrivers.Skip)]
    [InlineData("pgsql")]
    [InlineData("sqlite")]
    public Task EveryQueryKindReachesTheTenant(string driver) => TenancyDrivers.RunAsync(driver, async app =>
    {
        await app.CreateTenantsAsync("aa").ConfigureAwait(false);
        await app.UseAsync(services => TenancyWorkspace.InTenantAsync(services, "aa", async scoped =>
        {
            var connection = scoped.GetRequiredService<IDatabaseConnection>();
            Assert.Equal("tenant:aa", connection.Name);
            Assert.Same(connection.OnWrite().Driver, connection.Driver);
            Assert.NotNull(connection.ReadSource);
            Assert.NotNull(connection.WriteSource);
            await connection.ExecuteBatchAsync([SqlQuery.Raw("insert into items values ('1', 'one')"), SqlQuery.Raw("insert into items values ('2', 'two')")], Token).ConfigureAwait(false);
            var all = SqlQuery.Raw("select name from items order by id");
            var first = SqlQuery.Raw("select name from items where id = '1'");
            Assert.True(await connection.ExistsAsync(first, Token).ConfigureAwait(false));
            Assert.Equal("one", await connection.QueryFirstAsync(all, static row => row.GetString(0), Token).ConfigureAwait(false));
            Assert.Equal("one", await connection.QueryFirstOrDefaultAsync(all, static row => row.GetString(0), Token).ConfigureAwait(false));
            Assert.Equal("one", await connection.QuerySingleAsync(first, static row => row.GetString(0), Token).ConfigureAwait(false));
            Assert.Equal("one", await connection.QuerySingleOrDefaultAsync(first, static row => row.GetString(0), Token).ConfigureAwait(false));
            Assert.Equal(["one", "two"], await connection.StreamAsync(all, static row => row.GetString(0), Token).ToListAsync(Token).ConfigureAwait(false));
            Assert.Equal(2, await connection.TransactionAsync(async _ => (await NamesAsync(scoped).ConfigureAwait(false)).Count, cancellationToken: Token).ConfigureAwait(false));
            Assert.Equal("one", await connection.QueryMultipleAsync([first, all], static (grid, token) => grid.ReadSingleAsync(static row => row.GetString(0), token), Token).ConfigureAwait(false));
            Assert.Equal("one", await connection.QueryMultipleAsync(first, static (grid, token) => grid.ReadSingleAsync(static row => row.GetString(0), token), Token).ConfigureAwait(false));
            (string, object?)[] id = [("id", "2")];
            Assert.Equal("two", await connection.ScalarFileAsync<string>("tenant_item_name", id, Token).ConfigureAwait(false));
            Assert.Equal(["two"], await connection.QueryFileAsync("tenant_item_name", static row => row.GetString(0), id, Token).ConfigureAwait(false));
            Assert.Equal("two", await connection.QueryFileSingleAsync("tenant_item_name", static row => row.GetString(0), id, Token).ConfigureAwait(false));
            Assert.Equal("two", await connection.QueryFileFirstOrDefaultAsync("tenant_item_name", static row => row.GetString(0), id, Token).ConfigureAwait(false));
            Assert.Equal(["two"], await connection.StreamFileAsync("tenant_item_name", static row => row.GetString(0), id, Token).ToListAsync(Token).ConfigureAwait(false));
            Assert.Equal(System.Data.ConnectionState.Open, await connection.WithRawConnectionAsync(static (raw, _, _) => Task.FromResult(raw.State), cancellationToken: Token).ConfigureAwait(false));
        })).ConfigureAwait(false);
    });

    [Fact]
    public Task IdlePoolClosesButNeverWhileAScopeUsesIt() => TenancyDrivers.RunAsync("sqlite", async app =>
    {
        await app.CreateTenantsAsync("aa", "bb").ConfigureAwait(false);
        var time = new ManualTimeModule();
        await app.UseAsync(async services =>
        {
            var pool = services.GetRequiredService<TenantDatabasePool>();
            await TenancyWorkspace.InTenantAsync(services, "aa", async scoped =>
            {
                await AddAsync(scoped, "1", "aa").ConfigureAwait(false);
                await TenancyWorkspace.InTenantAsync(services, "bb", NamesAsync).ConfigureAwait(false);
                Assert.Equal(2, pool.OpenCount);
                time.Clock.Advance(TimeSpan.FromSeconds(299));
                Assert.Equal(2, pool.OpenCount);
                time.Clock.Advance(TimeSpan.FromSeconds(301));
                Assert.Equal(1, pool.OpenCount);
                Assert.Equal(["aa"], await NamesAsync(scoped).ConfigureAwait(false));
            }).ConfigureAwait(false);
            time.Clock.Advance(TimeSpan.FromSeconds(150));
            Assert.Equal(1, pool.OpenCount);
            time.Clock.Advance(TimeSpan.FromSeconds(300));
            Assert.Equal(0, pool.OpenCount);
            await TenancyWorkspace.InTenantAsync(services, "aa", async scoped => Assert.Equal(["aa"], await NamesAsync(scoped).ConfigureAwait(false))).ConfigureAwait(false);
        }, time).ConfigureAwait(false);
    });

    [Fact]
    public Task PoolsCloseSafelyDuringConcurrentUse() => TenancyDrivers.RunAsync("sqlite", async app =>
    {
        string[] codes = ["aa", "bb", "cc"];
        await app.CreateTenantsAsync(codes).ConfigureAwait(false);
        var time = new ManualTimeModule();
        await app.UseAsync(async services =>
        {
            foreach (var code in codes)
                await TenancyWorkspace.InTenantAsync(services, code, scoped => AddAsync(scoped, "1", code)).ConfigureAwait(false);
            var tenants = await services.GetRequiredService<ITenantStore>().ListAsync(Token).ConfigureAwait(false);
            using var stop = new CancellationTokenSource();
            var sweeper = Task.Run(async () =>
            {
                while (!stop.IsCancellationRequested)
                {
                    time.Clock.Advance(TimeSpan.FromSeconds(301));
                    await Task.Yield();
                }
            }, Token);
            await Parallel.ForEachAsync(Enumerable.Range(0, 300), Token, async (index, _) =>
            {
                var tenant = tenants[index % tenants.Count];
                await services.GetRequiredService<ITenancy>().RunAsync(tenant, async scoped =>
                {
                    Assert.Equal([tenant.Code], await NamesAsync(scoped).ConfigureAwait(false));
                    await Task.Yield();
                    Assert.Equal([tenant.Code], await NamesAsync(scoped).ConfigureAwait(false));
                }).ConfigureAwait(false);
            }).ConfigureAwait(false);
            await stop.CancelAsync().ConfigureAwait(false);
            await sweeper.ConfigureAwait(false);
        }, time).ConfigureAwait(false);
    });

    private static string TenantsTable(string driver) => driver == "pgsql" ? "framework.tenants" : "tenants";

    private static Task<int> AddAsync(IServiceProvider services, string id, string name) =>
        services.GetRequiredService<IDatabaseConnection>().ExecuteAsync($"insert into items (id, name) values ({id}, {name})", Token);

    private static Task<IReadOnlyList<string>> NamesAsync(IServiceProvider services) =>
        services.GetRequiredService<IDatabaseConnection>().QueryAsync(SqlQuery.Raw("select name from items order by id"), static row => row.GetString(0), Token);

    private static async Task RefusesEverythingAsync(IDatabaseConnection connection)
    {
        var query = SqlQuery.Raw("select name from items");
        await Assert.ThrowsAsync<TenantScopeMismatchException>(() => connection.QueryAsync(query, static row => row.GetString(0), Token)).ConfigureAwait(false);
        await Assert.ThrowsAsync<TenantScopeMismatchException>(() => connection.TransactionAsync(static _ => Task.CompletedTask, cancellationToken: Token)).ConfigureAwait(false);
        await Assert.ThrowsAsync<TenantScopeMismatchException>(() => connection.ExecuteFileAsync("any", cancellationToken: Token)).ConfigureAwait(false);
        Assert.Throws<TenantScopeMismatchException>(() => connection.WriteSource);
    }
}
