using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Tests.Support.Database;
using Larasharp.Tests.Support.Tenancy;
using Npgsql;
using System.Diagnostics;
using Xunit;

namespace Larasharp.Tests.Integration.Tenancy;

/// <summary>The SQL of a package reaches the right database, inside or outside the transaction of the caller.</summary>
[Trait("Category", "Integration")]
public sealed class PackageSqlTransactionTests
{
    private const string Package = "Sample.Notes";
    private const string Create = "create table if not exists notes (text varchar(50) not null)";
    private const string Add = "insert into notes (text) values (@text)";
    private const string List = "select text from notes order by text";

    private static readonly SqlAssembly Notes = new(
        ("pgsql.create", Create), ("pgsql.add", Add), ("pgsql.list", List), ("pgsql.where", "select current_database()::text"),
        ("sqlite.create", Create), ("sqlite.add", Add), ("sqlite.list", List), ("sqlite.where", "select file from pragma_database_list"));

    [DatabaseTheory, EveryDatabase]
    public Task OnlyTheSeparateWriteStaysWhenTheCallerRollsBack(string driver) => TenancyDrivers.RunAsync(driver, async app =>
    {
        await app.UseAsync(async services =>
        {
            var files = services.GetRequiredService<PackageSqlFiles>();
            var (central, separate) = await CreateAsync(files).ConfigureAwait(true);
            var watch = Stopwatch.StartNew();

            await RollBackAsync(services, async () =>
            {
                await central.ExecuteAsync("add", TenancyWorkspace.Token, ("text", "joined")).ConfigureAwait(false);
                await separate.ExecuteAsync("add", TenancyWorkspace.Token, ("text", "separate")).ConfigureAwait(false);
                Assert.Contains("joined", await ListAsync(central).ConfigureAwait(false));
                Assert.Equal(["separate"], await ListAsync(separate).ConfigureAwait(false));
            }).ConfigureAwait(true);

            // SQLite would wait for the whole DB_BUSY_TIMEOUT of ten seconds when both writes met in one file.
            Assert.InRange(watch.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(9));
            Assert.Equal(["separate"], await ListAsync(separate).ConfigureAwait(true));
            Assert.DoesNotContain("joined", await ListAsync(central).ConfigureAwait(true));
        }).ConfigureAwait(true);
    }, modules: new NotesModule());

    [DatabaseTheory, EveryDatabase]
    public Task ATenantScopeChangesNothing(string driver) => TenancyDrivers.RunAsync(driver, async app =>
    {
        await app.CreateTenantsAsync("aa").ConfigureAwait(true);
        await app.UseAsync(async services =>
        {
            var files = services.GetRequiredService<PackageSqlFiles>();
            await CreateAsync(files).ConfigureAwait(true);
            var outside = (Central: await WhereAsync(files.Central(Package)).ConfigureAwait(true), Separate: await WhereAsync(files.Separate(Package, "notes")).ConfigureAwait(true));
            Assert.Equal(driver == "pgsql", outside.Central == outside.Separate);

            await TenancyWorkspace.InTenantAsync(services, "aa", async scope =>
            {
                var inside = scope.GetRequiredService<PackageSqlFiles>();
                Assert.Equal(outside, (await WhereAsync(inside.Central(Package)).ConfigureAwait(false), await WhereAsync(inside.Separate(Package, "notes")).ConfigureAwait(false)));
                var tenant = scope.GetRequiredService<IDatabaseManager>().Connection();
                Assert.NotEqual(outside.Central, await WhereAsync(inside.On(Package, tenant)).ConfigureAwait(false));
                await tenant.TransactionAsync(async _ =>
                {
                    await inside.Separate(Package, "notes").ExecuteAsync("add", TenancyWorkspace.Token, ("text", "from the tenant")).ConfigureAwait(false);
                    return true;
                }, cancellationToken: TenancyWorkspace.Token).ConfigureAwait(false);
            }).ConfigureAwait(true);

            Assert.Equal(["from the tenant"], await ListAsync(files.Separate(Package, "notes")).ConfigureAwait(true));
        }).ConfigureAwait(true);
    }, modules: new NotesModule());

    /// <summary>The read server is another database here, so its name shows where a statement ran.</summary>
    [DatabaseFact]
    public Task NothingRunsOnAReadServer() => TemplateDatabase.RunFreshAsync(Environment.GetEnvironmentVariable("TEST_DATABASE_URL")!, async database =>
    {
        var write = new NpgsqlConnectionStringBuilder(database).Database!;
        var options = PostgresConnectionOptions.FromConnectionString(
            "default", database, new NpgsqlConnectionStringBuilder(database) { Database = "postgres" }.ConnectionString, sticky: false);
        var manager = new DatabaseManager(
            new Dictionary<string, IDatabaseDriver>(StringComparer.Ordinal) { ["pgsql"] = new PostgresDatabaseDriver() }, options);
        await using var managerLifetime = manager.ConfigureAwait(true);
        var files = new PackageSqlFiles(manager, PackageSql.FindAll(Package, Notes, SqlAssembly.Prefix));
        await using var filesLifetime = files.ConfigureAwait(true);

        Assert.Equal("postgres", await manager.CentralConnection().ScalarAsync<string>(SqlQuery.Raw("select current_database()::text"), TenancyWorkspace.Token).ConfigureAwait(true));
        Assert.Equal(write, await WhereAsync(files.Central(Package)).ConfigureAwait(true));
        Assert.Equal(write, await WhereAsync(files.Separate(Package, "notes")).ConfigureAwait(true));
        Assert.Equal(write, await WhereAsync(files.On(Package, manager.CentralConnection())).ConfigureAwait(true));
    }, TenancyWorkspace.Token);

    /// <summary>The cache creates its table with a file of several statements, whose first one takes a lock for the transaction.</summary>
    [DatabaseFact]
    public Task AFileWithSeveralStatementsIsOneTransactionOnPostgres() => TemplateDatabase.RunFreshAsync(Environment.GetEnvironmentVariable("TEST_DATABASE_URL")!, async database =>
    {
        var central = new CentralPostgres(database);
        await using var centralLifetime = central.ConfigureAwait(true);
        var half = new SqlAssembly(("pgsql.half", "create table half (id int); select 1 / 0;"), ("pgsql.find", "select to_regclass('half')::text"));
        var files = new PackageSqlFiles(central.Databases, PackageSql.FindAll(Package, half, SqlAssembly.Prefix));
        await using var filesLifetime = files.ConfigureAwait(true);
        var sql = files.Separate(Package, "notes");

        await Assert.ThrowsAsync<PostgresException>(() => sql.ExecuteAsync("half", TenancyWorkspace.Token)).ConfigureAwait(true);
        Assert.Equal([true], await sql.ListAsync("find", static row => row.IsDBNull(0), TenancyWorkspace.Token).ConfigureAwait(true));
    }, TenancyWorkspace.Token);

    private static async Task<(EmbeddedSql Central, EmbeddedSql Separate)> CreateAsync(PackageSqlFiles files)
    {
        var central = files.Central(Package);
        var separate = files.Separate(Package, "notes");
        await central.ExecuteAsync("create", TenancyWorkspace.Token).ConfigureAwait(false);
        await separate.ExecuteAsync("create", TenancyWorkspace.Token).ConfigureAwait(false);
        return (central, separate);
    }

    private static async Task RollBackAsync(IServiceProvider services, Func<Task> work)
    {
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => services.GetRequiredService<IDatabaseManager>().CentralConnection()
            .TransactionAsync<bool>(async _ =>
            {
                await work().ConfigureAwait(false);
                throw new InvalidOperationException("roll back");
            }, cancellationToken: TenancyWorkspace.Token)).ConfigureAwait(false);
        Assert.Equal("roll back", error.Message);
    }

    private static Task<List<string>> ListAsync(EmbeddedSql sql) => sql.ListAsync("list", static row => row.GetString(0), TenancyWorkspace.Token);

    private static Task<string?> WhereAsync(EmbeddedSql sql) => sql.FirstAsync("where", static row => row.GetString(0), TenancyWorkspace.Token);

    private sealed class NotesModule : IServiceProviderModule
    {
        public void Register(IServiceCollection services)
        {
            foreach (var files in PackageSql.FindAll(Package, Notes, SqlAssembly.Prefix))
                services.AddSingleton(files);
        }
    }
}
