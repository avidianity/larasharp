using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Tenancy;
using Larasharp.Framework.Tenancy.Databases;
using Larasharp.Tests.Support.Core;
using Larasharp.Tests.Support.Database;
using Npgsql;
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
        var error = Assert.Throws<InvalidOperationException>(() => connections.Settings(Sample));
        Assert.Contains("not supported", error.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("acme", error.Message, StringComparison.Ordinal);
    }

    private static Task<string?> ServerAsync(Action<TenancyOptions> change) => UseAsync(change, static connections => connections.Server);

    private static Task<PostgresConnectionOptions> SettingsAsync(Action<TenancyOptions> change) =>
        UseAsync(change, static connections => (PostgresConnectionOptions)connections.Settings(Sample));

    private static async Task<T> UseAsync<T>(Action<TenancyOptions> change, Func<TenantConnections, T> read)
    {
        using var fixture = new Fixture();
        await File.AppendAllTextAsync(
            fixture.PathName,
            "DB_CONNECTION=pgsql\nDB_HOST=primary.internal\nDB_READ_HOSTS=replica.internal\nDB_PORT=5432\n",
            TestContext.Current.CancellationToken).ConfigureAwait(true);
        var application = ApplicationOptions.Load(fixture.PathName);
        var options = new TenancyOptions();
        change(options);
        var manager = new DatabaseManager(new Dictionary<string, IDatabaseDriver> { ["pgsql"] = new PostgresDatabaseDriver() }, PostgresConnectionOptions.FromOptions(application.Database));
        await using var lifetime = manager.ConfigureAwait(true);
        return read(new TenantConnections(manager, options));
    }
}
