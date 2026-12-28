using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Contracts;
using Larasharp.Framework.Cache.Drivers;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Testing;
using Larasharp.Tests.Support.Database;
using Larasharp.Tests.Integration.Tenancy;
using Larasharp.Tests.Support.Tenancy;
using Npgsql;
using StackExchange.Redis;
using System.Globalization;
using Xunit;

namespace Larasharp.Tests.Integration.Cache;

public sealed class CacheContractTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);
    private static readonly string[] Prefixes = ["data:", "locks:", "claim:"];

    [Fact]
    public async Task Array()
    {
        using var cache = new ArrayCache();
        await VerifyAsync(cache);
    }

    [Fact]
    public async Task Sqlite()
    {
        var databases = new DatabaseManager(
            new Dictionary<string, IDatabaseDriver>(StringComparer.Ordinal) { ["sqlite"] = new SqliteDatabaseDriver() },
            new SqliteConnectionOptions("default", ":memory:"));
        await using var lifetime = databases.ConfigureAwait(true);
        var files = CentralPostgres.CreateFiles(databases);
        await using var filesLifetime = files.ConfigureAwait(true);
        await VerifyAsync(new DatabaseCache(files));
    }

    [Fact(Skip = "Requires disposable service", SkipUnless = nameof(CacheTests.DatabaseEnabled), SkipType = typeof(CacheTests))]
    public Task Database() => TemplateDatabase.RunAsync(Environment.GetEnvironmentVariable("DRIVER_POSTGRES")!, async database =>
    {
        var central = new CentralPostgres(database);
        await using var lifetime = central.ConfigureAwait(true);
        await VerifyAsync(new DatabaseCache(central.Files)).ConfigureAwait(true);
    }, Token);

    [Fact(Skip = "Requires disposable service", SkipUnless = nameof(CacheTests.RedisEnabled), SkipType = typeof(CacheTests))]
    public async Task Redis()
    {
        using var connection = await ConnectionMultiplexer.ConnectAsync(Environment.GetEnvironmentVariable("DRIVER_REDIS")!);
        var database = connection.GetDatabase();
        var driver = new RedisCache(database);
        await VerifyAsync(driver);
        var scope = "locks:" + Guid.NewGuid().ToString("N");
        await Task.WhenAll(Enumerable.Range(0, 500).Select(async i =>
        {
            var key = i.ToString(CultureInfo.InvariantCulture);
            Assert.NotNull(await driver.ExecuteAsync(new(scope, key, CacheVerb.Add, "owner", Window), Token).ConfigureAwait(false));
            var redisKey = $"framework:{scope.Length}:{scope}:{key}";
            Assert.Equal(RedisType.String, await database.KeyTypeAsync(redisKey).ConfigureAwait(false));
            Assert.True(await database.KeyTimeToLiveAsync(redisKey).ConfigureAwait(false) > TimeSpan.Zero);
            await driver.ExecuteAsync(new(scope, key, CacheVerb.Release, Expected: "owner"), Token).ConfigureAwait(false);
        }));
    }

    [Fact]
    public async Task Acme()
    {
        var databases = new DatabaseManager(
            new Dictionary<string, IDatabaseDriver>(StringComparer.Ordinal) { ["acme"] = new AcmeDatabaseDriver() },
            new SqliteConnectionOptions("default", ":memory:") { Driver = "acme" });
        await using var lifetime = databases.ConfigureAwait(true);
        const string prefix = "Larasharp.Framework.Cache.Sql.sqlite.";
        var assembly = typeof(DatabaseCache).Assembly;
        var queries = assembly.GetManifestResourceNames().Where(name => name.StartsWith(prefix, StringComparison.Ordinal)).Select(name =>
        {
            using var stream = assembly.GetManifestResourceStream(name)!;
            using var reader = new StreamReader(stream);
            return ("acme." + name[prefix.Length..^4], reader.ReadToEnd().Replace("cache_", "acme_", StringComparison.Ordinal));
        });
        var dialect = new SqlAssembly([.. queries, ("acme.migrations.1_acme", "create table acme_marker(id integer);")]);
        var files = new PackageSqlFiles(databases, PackageSql.FindAll("Larasharp.Cache.Database", dialect, SqlAssembly.Prefix));
        await using var filesLifetime = files.ConfigureAwait(true);
        files.Check();
        await VerifyAsync(new DatabaseCache(files));
    }

    [DatabaseTheory, EveryDatabase]
    public Task TenantRollbackKeepsCentralEntries(string driver) => TenancyDrivers.RunAsync(driver, async app =>
    {
        await app.CreateTenantsAsync("aa").ConfigureAwait(true);
        await app.UseAsync(async services =>
        {
            var scope = Guid.NewGuid().ToString("N");
            await TenancyWorkspace.InTenantAsync(services, "aa", async tenant =>
            {
                var cache = new DatabaseCache(tenant.GetRequiredService<PackageSqlFiles>());
                var connection = tenant.GetRequiredService<IDatabaseManager>().Connection();
                var error = await Assert.ThrowsAsync<InvalidOperationException>(() => connection.TransactionAsync<bool>(async _ =>
                {
                    foreach (var prefix in Prefixes)
                        Assert.NotNull(await cache.ExecuteAsync(new(prefix + scope, "id", CacheVerb.Add, "owner", Window), Token).ConfigureAwait(false));
                    throw new InvalidOperationException("rollback");
                }, cancellationToken: Token)).ConfigureAwait(false);
                Assert.Equal("rollback", error.Message);
            }).ConfigureAwait(true);
            var central = new DatabaseCache(services.GetRequiredService<PackageSqlFiles>());
            foreach (var prefix in Prefixes)
                Assert.Equal("owner", (await central.ExecuteAsync(new(prefix + scope, "id", CacheVerb.Get), Token).ConfigureAwait(true))?.Value);
        }).ConfigureAwait(true);
    });

    [DatabaseFact]
    public Task CacheNeverReadsFromTheReplica() => TemplateDatabase.RunAsync(Environment.GetEnvironmentVariable("TEST_DATABASE_URL")!, async database =>
    {
        var replica = new NpgsqlConnectionStringBuilder(database) { Database = "postgres", Options = "-c default_transaction_read_only=on" };
        var manager = new DatabaseManager(
            new Dictionary<string, IDatabaseDriver>(StringComparer.Ordinal) { ["pgsql"] = new PostgresDatabaseDriver() },
            PostgresConnectionOptions.FromConnectionString("default", database, replica.ConnectionString, sticky: false));
        await using var lifetime = manager.ConfigureAwait(true);
        var files = CentralPostgres.CreateFiles(manager);
        await using var filesLifetime = files.ConfigureAwait(true);
        await VerifyAsync(new DatabaseCache(files)).ConfigureAwait(true);
    }, Token);

    [DatabaseFact]
    public Task AcquiredLockUsesLoggedTable() => TemplateDatabase.RunAsync(Environment.GetEnvironmentVariable("TEST_DATABASE_URL")!, async database =>
    {
        var central = new CentralPostgres(database);
        await using var lifetime = central.ConfigureAwait(true);
        var store = new CacheStore(new DatabaseCache(central.Files), "test", () => DateTimeOffset.UtcNow);
        var owner = await store.AcquireAsync("leader", Window).ConfigureAwait(true);
        Assert.NotNull(owner);
        using var query = central.Source.CreateCommand("""
            select c.relpersistence::text from framework.cache_locks l
            join pg_class c on c.oid = l.tableoid where l.key = 'leader' and l.value = $1
            """);
        query.Parameters.AddWithValue(owner);
        Assert.Equal("p", await query.ExecuteScalarAsync(Token).ConfigureAwait(true));
    }, Token);

    internal static DatabaseManager FileDatabase(string path) => new(
        new Dictionary<string, IDatabaseDriver>(StringComparer.Ordinal) { ["sqlite"] = new SqliteDatabaseDriver() },
        new SqliteConnectionOptions("default", path));

    [Fact]
    public async Task SeparateFilesInheritPrivateMode()
    {
        if (OperatingSystem.IsWindows())
            return;
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(folder.FullName, "app.sqlite");
            File.WriteAllBytes(path, []);
            var mode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            File.SetUnixFileMode(path, mode);
            var databases = FileDatabase(path);
            await using var lifetime = databases.ConfigureAwait(true);
            var files = CentralPostgres.CreateFiles(databases);
            await using var filesLifetime = files.ConfigureAwait(true);
            await new DatabaseCache(files).InitializeAsync(Token);
            var cache = Path.ChangeExtension(path, "cache.sqlite");
            foreach (var file in new[] { cache, cache + "-wal", cache + "-shm" })
                Assert.Equal(mode, File.GetUnixFileMode(file));
        }
        finally
        {
            folder.Delete(true);
        }
    }

    [Fact]
    public void AFileOfAnotherUserWithTheRightModeIsLeftAlone()
    {
        if (OperatingSystem.IsWindows())
            return;
        // This file belongs to root, so opening it for writing or setting its mode fails for any other user.
        const string path = "/etc/hosts";
        using var source = SqliteDataSource.Create(new SqliteConnectionOptions("default", path) { ModeSource = path });
        source.EnsureReadable();
    }

    private static Task VerifyAsync(ICacheDriver driver) =>
        DriverContracts.VerifyCacheDriverAsync(() => driver, cancellationToken: Token);
}
