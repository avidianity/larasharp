using Larasharp.App.Bootstrap;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Console;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Tenancy;
using Larasharp.Framework.Tenancy.Databases;
using Larasharp.Framework.Tenancy.Exceptions;
using Larasharp.Tests.Support.Core;
using Larasharp.Tests.Support.Database;
using Npgsql;
using System.Data.Common;
using System.Reflection;
using System.Security.Cryptography;
using Xunit;

namespace Larasharp.Tests.Unit.Tenancy;

public sealed class TenantConnectionsTests
{
    private static readonly Tenant Sample = new(Guid.NewGuid(), "aa", "aa", "UTC", TenantStatus.Active, "app_12");

    [Fact]
    public async Task MissingDatabaseDoesNotMatchPrefixNameOnBothDrivers()
    {
        var postgresError = new PostgresException("database \"app_123\" does not exist", "FATAL", "FATAL", PostgresErrorCodes.InvalidCatalogName);
        var postgresExact = new PostgresException("la base de données « app_12 » n'existe pas", "FATAL", "FATAL", PostgresErrorCodes.InvalidCatalogName);
        await UseAsync(static _ => { }, connections =>
        {
            Assert.False(connections.IsMissingDatabase(postgresError, Sample));
            Assert.True(connections.IsMissingDatabase(postgresExact, Sample));
            return true;
        }).ConfigureAwait(true);

        var sqliteDriver = new SqliteDatabaseDriver();
        var sqliteManager = new DatabaseManager(
            new Dictionary<string, IDatabaseDriver> { ["sqlite"] = sqliteDriver },
            new SqliteConnectionOptions("default", ":memory:"));
        await using (sqliteManager.ConfigureAwait(true))
        {
            var connections = new TenantConnections(sqliteManager, new TenancyOptions());
            Assert.False(connections.IsMissingDatabase(new FileNotFoundException("SQLite database file 'app_123.sqlite' does not exist."), Sample));
            Assert.False(connections.IsMissingDatabase(new FileNotFoundException("SQLite database file 'database/tenants/app_123.sqlite' does not exist."), Sample));
            Assert.True(connections.IsMissingDatabase(new FileNotFoundException("SQLite database file 'app_12.sqlite' does not exist."), Sample));
            Assert.True(connections.IsMissingDatabase(new FileNotFoundException("SQLite database file 'database/tenants/app_12.sqlite' does not exist."), Sample));
        }
    }

    [Fact]
    public async Task ReadHostsOfTheCentralServerServeOnlyTenantsOnThatServer()
    {
        Assert.Equal(["replica.internal"], (await SettingsAsync(static _ => { }).ConfigureAwait(true)).ReadHosts);
        Assert.Equal(["replica.internal"], (await SettingsAsync(static options => options.DatabaseUsername = "tenants").ConfigureAwait(true)).ReadHosts);
        Assert.Empty((await SettingsAsync(static options => options.DatabaseHost = "tenants.internal").ConfigureAwait(true)).ReadHosts);
        var port = await SettingsAsync(static options => options.DatabasePort = 6432).ConfigureAwait(true);
        Assert.Empty(port.ReadHosts);
        Assert.Equal(("primary.internal", 6432), (port.Host, port.Port));
    }

    [Fact]
    public async Task CentralConnectionStringWithReadStringKeepsReadOnlyOnCentralServer()
    {
        var central = PostgresConnectionOptions.FromConnectionString(
            "default",
            "Host=primary.internal;Port=5432;Database=central;Username=app;Password=secret",
            "Host=replica.internal;Port=5432;Database=central;Username=reader;Password=secret");
        var manager = new DatabaseManager(new Dictionary<string, IDatabaseDriver> { ["pgsql"] = new PostgresDatabaseDriver() }, central);
        await using var lifetime = manager.ConfigureAwait(true);

        var same = (PostgresConnectionOptions)new TenantConnections(manager, new TenancyOptions()).Settings(Sample);
        Assert.True(same.HasReadReplica);
        Assert.Equal("app_12", new NpgsqlConnectionStringBuilder(same.BuildConnectionString(readOnly: true)).Database);
        Assert.Equal("replica.internal", new NpgsqlConnectionStringBuilder(same.BuildConnectionString(readOnly: true)).Host);

        var otherOptions = new TenancyOptions { DatabaseHost = "tenants.internal", DatabasePort = 6432 };
        var otherConnections = new TenantConnections(manager, otherOptions);
        var other = (PostgresConnectionOptions)otherConnections.Settings(Sample);
        Assert.False(other.HasReadReplica);
        Assert.Null(other.ReadConnectionString);
        Assert.Equal("tenants.internal", new NpgsqlConnectionStringBuilder(other.BuildConnectionString(readOnly: false)).Host);
        Assert.Equal(6432, new NpgsqlConnectionStringBuilder(other.BuildConnectionString(readOnly: false)).Port);
        Assert.Equal("tenants.internal:6432", otherConnections.Server);
    }

    /// <summary>A cell compares this name with the central table, so a missing half comes from the central settings.</summary>
    [Fact]
    public async Task ServerIsNamedOnlyWhenItIsNotTheCentralOne()
    {
        Assert.Null(await ServerAsync(static options => options.DatabaseUsername = "tenants").ConfigureAwait(true));
        Assert.Equal("tenants.internal:5432", await ServerAsync(static options => options.DatabaseHost = "tenants.internal").ConfigureAwait(true));
        Assert.Equal("primary.internal:6432", await ServerAsync(static options => options.DatabasePort = 6432).ConfigureAwait(true));
    }

    [Fact]
    public async Task SqliteDriverTurnsTenantNameAndDirectoryIntoFilePath()
    {
        var central = new SqliteConnectionOptions("default", "/srv/app/central.sqlite")
        {
            BasePath = "/srv/app",
            DatabaseDirectory = "storage/tenants",
        };
        var manager = new DatabaseManager(new Dictionary<string, IDatabaseDriver> { ["sqlite"] = new SqliteDatabaseDriver() }, central);
        await using var lifetime = manager.ConfigureAwait(true);

        var settings = Assert.IsType<SqliteConnectionOptions>(new TenantConnections(manager, new TenancyOptions()).Settings(Sample));
        Assert.Equal(Path.Combine("/srv/app", "storage/tenants", "app_12.sqlite"), settings.Database);
    }

    [Fact]
    public async Task DriverWithoutDatabaseServerReportsNotSupported()
    {
        var driver = new AcmeDatabaseDriver();
        var options = driver.ReadSettings(new Env(new Dictionary<string, string> { ["ACME_FILE"] = ":memory:" }), "default", "");
        var manager = new DatabaseManager(new Dictionary<string, IDatabaseDriver> { ["acme"] = driver }, options);
        await using var lifetime = manager.ConfigureAwait(true);

        var connections = new TenantConnections(manager, new TenancyOptions());
        var error = Assert.Throws<TenancyException>(() => connections.Settings(Sample));
        Assert.Contains("not supported", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("acme", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task CommandsRefuseDriverWithoutDatabaseServerWithoutWritingTenantRow()
    {
        using var workspace = new TempWorkspace();
        var sample = await File.ReadAllTextAsync(Path.Combine(ProjectRoot.Find(AppContext.BaseDirectory), ".env.example"), TestContext.Current.CancellationToken).ConfigureAwait(true);
        workspace.WriteOwnerOnly(".env", sample + $"""


            APP_ENV=testing
            APP_NAME=AcmeTenancy
            APP_KEY=base64:{Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))}
            APP_URL=https://localhost
            DB_CONNECTION=acme
            ACME_FILE={workspace.PathOf("central.db")}
            QUEUE_CONNECTION=sync
            CACHE_STORE=array
            FILESYSTEM_DISK=local
            FILESYSTEM_URL=https://localhost/files/
            FILESYSTEM_KEY={RandomNumberGenerator.GetHexString(64, lowercase: true)}
            LOG_CHANNEL=null
            MAIL_MAILER=log
            OTEL_ENABLED=false
            """);

        var definition = ApplicationDefinition.Create(typeof(Application).Assembly)
            .WithPackages(static () => [new TenancyServiceProvider()])
            .WithProviders(static () => [new AcmeTenancySqlProvider()]);

        async Task<(int Exit, string Output)> RunAsync(params string[] arguments)
        {
            using var output = new StringWriter();
            var exit = await definition.CreateConsole(workspace.Root).RunAsync(arguments, output, output, input: null, TestContext.Current.CancellationToken).ConfigureAwait(false);
            return (exit, output.ToString());
        }

        var installed = await RunAsync("tenant:install").ConfigureAwait(true);
        Assert.True(installed.Exit == 0, installed.Output);
        var migrated = await RunAsync("migrate").ConfigureAwait(true);
        Assert.True(migrated.Exit == 0, migrated.Output);

        var create = await RunAsync("tenant:create", "beta", "--hostname=beta.example.com").ConfigureAwait(true);
        Assert.Equal(1, create.Exit);
        Assert.Contains("not supported", create.Output, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("acme", create.Output, StringComparison.Ordinal);

        var list = await RunAsync("tenant:list").ConfigureAwait(true);
        Assert.Equal(0, list.Exit);
        Assert.DoesNotContain("beta", list.Output, StringComparison.Ordinal);

        var migrate = await RunAsync("tenant:migrate").ConfigureAwait(true);
        Assert.Equal(1, migrate.Exit);
        Assert.Contains("not supported", migrate.Output, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("acme", migrate.Output, StringComparison.Ordinal);
    }

    private static Task<string?> ServerAsync(Action<TenancyOptions> change) => UseAsync(change, static connections => connections.Server);

    private static Task<PostgresConnectionOptions> SettingsAsync(Action<TenancyOptions> change) =>
        UseAsync(change, static connections => (PostgresConnectionOptions)connections.Settings(Sample));

    private static async Task<T> UseAsync<T>(Action<TenancyOptions> change, Func<TenantConnections, T> read)
    {
        using var fixture = new Fixture();
        await File.AppendAllTextAsync(
            fixture.PathName,
            "DB_CONNECTION=pgsql\nDB_HOST=primary.internal\nDB_READ_HOSTS=replica.internal\nDB_PORT=5432\nDB_PASSWORD=secret\n",
            TestContext.Current.CancellationToken).ConfigureAwait(true);
        var application = SettingsStore.Load(fixture.PathName);
        var options = new TenancyOptions();
        change(options);
        var manager = new DatabaseManager(
            new Dictionary<string, IDatabaseDriver> { ["pgsql"] = new PostgresDatabaseDriver() },
            application.Get<PostgresSettings>().ToConnectionOptions());
        await using var lifetime = manager.ConfigureAwait(true);
        return read(new TenantConnections(manager, options));
    }

    private sealed class AcmeTenancySqlProvider : IServiceProviderModule
    {
        public void Register(IServiceCollection services)
        {
            services.AddDatabaseDriver<AcmeDatabaseDriver>("acme");
            services.AddSingleton(new PackageSql("Larasharp.Tenancy", "acme", new AcmeTenancySqlAssembly(), "Larasharp.Framework.Tenancy.Sql"));
        }
    }

    private sealed class AcmeTenancySqlAssembly : Assembly
    {
        private const string SqlitePrefix = "Larasharp.Framework.Tenancy.Sql.sqlite.";
        private const string AcmePrefix = "Larasharp.Framework.Tenancy.Sql.acme.";
        private static readonly Assembly Inner = typeof(TenancyServiceProvider).Assembly;

        public override string[] GetManifestResourceNames() =>
            [.. Inner.GetManifestResourceNames().Where(static n => n.StartsWith(SqlitePrefix, StringComparison.Ordinal)).Select(static n => AcmePrefix + n[SqlitePrefix.Length..])];

        public override Stream? GetManifestResourceStream(string name) =>
            name.StartsWith(AcmePrefix, StringComparison.Ordinal)
                ? Inner.GetManifestResourceStream(SqlitePrefix + name[AcmePrefix.Length..])
                : null;
    }

    [Fact]
    public Task PoolLeaseDoesNotLeakRefCountWhenCreateScopeThrows() =>
        WithSqlitePoolAsync(async (pool, _) =>
        {
            Assert.Throws<InvalidOperationException>(() => pool.Lease(Sample, _ => throw new InvalidOperationException("scope failed")));
            Assert.Equal(1, pool.OpenCount);
            await pool.CloseUnusedAsync(Sample).ConfigureAwait(true);
            Assert.Equal(0, pool.OpenCount);
        });

    [Fact]
    public Task PoolLeaseReleasesRefCountWhenConnectionDisposeThrows() =>
        WithSqlitePoolAsync(async (pool, sqliteDriver) =>
        {
            var lease = pool.Lease(Sample, _ => new DatabaseConnection("tenant", sqliteDriver, new TrackingDisposeDataSource(throwOnDispose: true), ownsSources: true));
            Assert.Throws<InvalidOperationException>(() => lease.Dispose());
            Assert.Equal(1, pool.OpenCount);
            await pool.CloseUnusedAsync(Sample).ConfigureAwait(true);
            Assert.Equal(0, pool.OpenCount);
        });

    [Fact]
    public async Task PoolDisposeAsyncDisposesRemainingConnectionsWhenOneThrows()
    {
        var opened = new List<TrackingDisposeDataSource>(2);
        var second = new Tenant(Guid.NewGuid(), "bb", "bb", "UTC", TenantStatus.Active, "app_13");
        var sqliteDriver = new SqliteDatabaseDriver();
        var manager = new DatabaseManager(
            new Dictionary<string, IDatabaseDriver> { ["sqlite"] = sqliteDriver },
            new SqliteConnectionOptions("default", ":memory:"));
        await using (manager.ConfigureAwait(true))
        {
            var connections = new TenantConnections(manager, new TenancyOptions());
            var pool = new TenantDatabasePool(connections, new TenancyOptions(), TimeProvider.System, tenant =>
            {
                var source = new TrackingDisposeDataSource(throwOnDispose: tenant.Id == Sample.Id);
                opened.Add(source);
                return new DatabaseConnection(tenant.DatabaseName, sqliteDriver, source, ownsSources: true);
            });
            try
            {
                using (pool.Lease(Sample))
                using (pool.Lease(second))
                {
                }

                await Assert.ThrowsAsync<InvalidOperationException>(async () => await pool.DisposeAsync().ConfigureAwait(true)).ConfigureAwait(true);
            }
            finally
            {
                await pool.DisposeAsync().ConfigureAwait(true);
            }

            Assert.Equal(2, opened.Count);
            Assert.All(opened, static source => Assert.True(source.Disposed));
        }
    }

    private static async Task WithSqlitePoolAsync(Func<TenantDatabasePool, IDatabaseDriver, Task> action)
    {
        var tempDir = Directory.CreateTempSubdirectory("tenant-pool-lease-");
        try
        {
            var centralPath = Path.Combine(tempDir.FullName, "central.sqlite");
            var tenantPath = Path.Combine(tempDir.FullName, "app_12.sqlite");
            await File.WriteAllBytesAsync(centralPath, [], TestContext.Current.CancellationToken).ConfigureAwait(true);
            await File.WriteAllBytesAsync(tenantPath, [], TestContext.Current.CancellationToken).ConfigureAwait(true);
            var sqliteDriver = new SqliteDatabaseDriver();
            var centralOptions = new SqliteConnectionOptions("default", centralPath)
            {
                BasePath = tempDir.FullName,
                DatabaseDirectory = ".",
            };
            var sqliteManager = new DatabaseManager(
                new Dictionary<string, IDatabaseDriver> { ["sqlite"] = sqliteDriver },
                centralOptions);
            await using (sqliteManager.ConfigureAwait(true))
            {
                var connections = new TenantConnections(sqliteManager, new TenancyOptions());
                var pool = new TenantDatabasePool(connections, new TenancyOptions(), TimeProvider.System);
                await using (pool.ConfigureAwait(true))
                    await action(pool, sqliteDriver).ConfigureAwait(true);
            }
        }
        finally
        {
            tempDir.Delete(recursive: true);
        }
    }

    private sealed class TrackingDisposeDataSource(bool throwOnDispose) : DbDataSource
    {
        public bool Disposed { get; private set; }

        public override string ConnectionString => string.Empty;

        protected override DbConnection CreateDbConnection() => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            Disposed = true;
            base.Dispose(disposing);
            if (throwOnDispose)
                throw new InvalidOperationException("dispose failed");
        }
    }
}
