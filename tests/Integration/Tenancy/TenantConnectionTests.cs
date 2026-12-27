using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Framework.Tenancy.Databases;
using Larasharp.Framework.Tenancy.Exceptions;
using Larasharp.Tests.Support.Tenancy;
using Npgsql;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy;

[Trait("Category", "Integration")]
public sealed class TenantConnectionTests
{
    private static readonly string[] Codes = ["aa", "bb"];

    private static CancellationToken Token => TenancyWorkspace.Token;

    [DatabaseTheory, EveryDatabase]
    public Task TenantsNeverSeeTheRowsOfEachOther(string driver) => TenancyDrivers.RunAsync(driver, async app =>
    {
        await app.CreateTenantsAsync("aa", "bb").ConfigureAwait(false);
        await app.UseAsync(async services =>
        {
            foreach (var code in Codes)
                await TenancyWorkspace.InTenantAsync(services, code, scoped => AddAsync(scoped, "same", code)).ConfigureAwait(false);
            foreach (var code in Codes)
                await TenancyWorkspace.InTenantAsync(services, code, async scoped => Assert.Equal([code], await NamesAsync(scoped).ConfigureAwait(false))).ConfigureAwait(false);

            var central = services.GetRequiredService<IDatabaseManager>().CentralConnection();
            await Assert.ThrowsAnyAsync<System.Data.Common.DbException>(() => central.QueryAsync(SqlQuery.Raw("select name from items"), static row => row.GetString(0), Token)).ConfigureAwait(false);
            await services.GetRequiredService<ITenancy>().RunCentralAsync(async scoped =>
            {
                Assert.Throws<NoCurrentTenantException>(() => scoped.GetRequiredService<IDatabaseConnection>());
                Assert.Equal(2, await scoped.GetRequiredService<ICentralDatabase>().Connection.ScalarAsync<long>(SqlQuery.Raw($"select count(*) from {TenantsTable(driver)}"), Token).ConfigureAwait(false));
            }).ConfigureAwait(false);
        }).ConfigureAwait(false);
    });

    [DatabaseTheory, EveryDatabase]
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

    [DatabaseTheory, EveryDatabase]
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

    [DatabaseTheory, EveryDatabase]
    public Task EveryQueryKindReachesTheTenant(string driver) => TenancyDrivers.RunAsync(driver, async app =>
    {
        await app.CreateTenantsAsync("aa").ConfigureAwait(false);
        await app.UseAsync(services => TenancyWorkspace.InTenantAsync(services, "aa", async scoped =>
        {
            var connection = scoped.GetRequiredService<IDatabaseConnection>();
            Assert.Equal("tenant:aa", connection.Name);
            Assert.Same(connection.OnWrite().Driver, connection.Driver);
            var writer = connection.OnWrite();
            Assert.Same(writer, writer.OnWrite());
            await writer.DisposeAsync().ConfigureAwait(false);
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

    [DatabaseTheory, InlineData("pgsql")]
    public Task TenantDatabasesCanHaveTheirOwnServerAndUser(string driver)
    {
        var server = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("TEST_DATABASE_URL"));
        var user = "u" + Guid.NewGuid().ToString("N");
        return TenancyDrivers.RunAsync(
            driver,
            async app =>
            {
                await CentralAsync(app, $"create role {user} login createdb password '{user}'").ConfigureAwait(false);
                await app.CreateTenantsAsync("aa").ConfigureAwait(false);
                await app.UseAsync(services => TenancyWorkspace.InTenantAsync(services, "aa", async scoped =>
                {
                    var name = SqlQuery.Raw("select current_user::text");
                    Assert.Equal(user, await scoped.GetRequiredService<IDatabaseConnection>().ScalarAsync<string>(name, Token).ConfigureAwait(false));
                    Assert.NotEqual(user, await scoped.GetRequiredService<ICentralDatabase>().Connection.ScalarAsync<string>(name, Token).ConfigureAwait(false));
                })).ConfigureAwait(false);
                await CentralAsync(app, $"drop database {app.DatabaseName("aa")} with (force)").ConfigureAwait(false);
                await CentralAsync(app, $"drop role {user}").ConfigureAwait(false);
            },
            $"TENANCY_DB_HOST={server.Host}\nTENANCY_DB_PORT={server.Port}\nTENANCY_DB_USERNAME={user}\nTENANCY_DB_PASSWORD={user}");
    }

    [Fact]
    public Task SqliteTenantFilesLiveInConfiguredDirectory() => TenancyDrivers.RunAsync(
        "sqlite",
        async app =>
        {
            await app.CreateTenantsAsync("beta").ConfigureAwait(false);
            await app.RunAsync("tenant:migrate", "--tenant=beta").ConfigureAwait(false);
            Assert.True(File.Exists(app.PathOf("storage", "tenants", app.DatabaseName("beta") + ".sqlite")));
            Assert.False(File.Exists(app.PathOf("database", "tenants", app.DatabaseName("beta") + ".sqlite")));
        },
        "DB_SQLITE_DIR=storage/tenants");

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
            // SQLite blocks its thread, so a few workers leave the thread pool to the tests that run at the same time.
            await Parallel.ForEachAsync(Enumerable.Range(0, 300), new ParallelOptions { MaxDegreeOfParallelism = 4, CancellationToken = Token }, async (index, _) =>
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

    private static Task CentralAsync(TenancyWorkspace app, string sql) => app.UseAsync(services =>
        services.GetRequiredService<IDatabaseManager>().CentralConnection().ExecuteAsync(SqlQuery.Raw(sql), Token));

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
