using Larasharp.App.Bootstrap;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Tests.Support.Core;
using Larasharp.Tests.Support.Database;
using Larasharp.Tests.Unit.Database;
using System.Globalization;
using Xunit;

namespace Larasharp.Tests.Unit.Configuration;

/// <summary>Verifies that Database* packages own, read, check, and mask their own settings.</summary>
public sealed class DatabaseSettingsTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ThirdPartyDriverIgnoresPostgresAndSqliteValues()
    {
        using var workspace = new TempWorkspace();
        var file = Path.Combine(workspace.Root, "acme.db");
        SqliteTestFixture.WriteSqliteEnv(workspace, "AcmeApp", "acme", "unused");
        await File.AppendAllTextAsync(
            Path.Combine(workspace.Root, ".env"),
            $"ACME_FILE={file}\nDB_PORT=0\nDB_JOURNAL_MODE=custom\nDB_SYNCHRONOUS=custom\nDB_READ_HOSTS=replica\nDB_SSLMODE=Require\n",
            Token);

        var options = ApplicationOptions.Load(Path.Combine(workspace.Root, ".env"));
        var services = new ServiceCollection();
        services.AddLogging();
        var configuration = new ConfigurationServiceProvider(options);
        configuration.Register(services);
        new DatabaseServiceProvider().Register(services);
        new PostgresDatabaseServiceProvider().Register(services);
        new SqliteDatabaseServiceProvider().Register(services);
        new AcmeDatabaseServiceProvider(canStart: true).Register(services);

        var provider = services.BuildServiceProvider();
        await using var lifetime = provider.ConfigureAwait(false);
        await configuration.BootAsync(provider, Token);

        var manager = provider.GetRequiredService<IDatabaseManager>();
        Assert.Equal("acme", manager.CentralOptions.Driver);
    }

    [Fact]
    public async Task InstalledButUnselectedDriversDemandNothing()
    {
        var sqliteEnv = BaseEnv(("DB_CONNECTION", "sqlite"), ("DB_DATABASE", ":memory:"));
        await StartAsync(sqliteEnv);

        var postgresEnv = BaseEnv(
            ("DB_CONNECTION", "pgsql"),
            ("DB_HOST", "primary"),
            ("DB_PORT", "5432"),
            ("DB_DATABASE", "app"),
            ("DB_USERNAME", "app"),
            ("DB_PASSWORD", "secret"));
        await StartAsync(postgresEnv);

        var unconfiguredEnv = BaseEnv();
        await StartAsync(unconfiguredEnv);
    }

    [Theory]
    [InlineData("pgsql", "DB_HOST", "", "DB_HOST is required.")]
    [InlineData("pgsql", "DB_DATABASE", "", "DB_DATABASE is required.")]
    [InlineData("pgsql", "DB_USERNAME", "", "DB_USERNAME is required.")]
    [InlineData("pgsql", "DB_PASSWORD", "", "DB_PASSWORD is required.")]
    [InlineData("pgsql", "DB_PASSWORD", "change-me", "DB_PASSWORD still has the value of the example file.")]
    [InlineData("sqlite", "DB_DATABASE", "", "DB_DATABASE is required.")]
    public async Task SelectedDriverChecksMissingValuesAtStartupNotRead(string driver, string key, string value, string expected)
    {
        var env = driver == "pgsql"
            ? BaseEnv(
                ("APP_ENV", "production"),
                ("DB_CONNECTION", "pgsql"),
                ("DB_HOST", "primary"),
                ("DB_PORT", "5432"),
                ("DB_DATABASE", "app"),
                ("DB_USERNAME", "app"),
                ("DB_PASSWORD", "secret"),
                (key, value))
            : BaseEnv(("APP_ENV", "production"), ("DB_CONNECTION", "sqlite"), ("DB_DATABASE", ":memory:"), (key, value));

        var options = ApplicationOptions.FromEnvironment(env);
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => StartAsync(options));
        Assert.Equal(expected, error.Message);
    }

    [Theory]
    [InlineData("APP_ENV", "production", "DB_PASSWORD", "", "DB_PASSWORD is required.")]
    [InlineData("APP_ENV", "production", "DB_PASSWORD", "change-me", "DB_PASSWORD still has the value of the example file.")]
    [InlineData("CACHE_STORE", "database", "DB_PASSWORD", "", "DB_PASSWORD is required.")]
    [InlineData("QUEUE_CONNECTION", "database", "DB_PASSWORD", "change-me", "DB_PASSWORD still has the value of the example file.")]
    public async Task ProductionAndPackageNeedsFailInCheckNotRead(string triggerKey, string triggerValue, string dbKey, string dbValue, string expected)
    {
        var env = BaseEnv(
            (triggerKey, triggerValue),
            ("DB_HOST", "primary"),
            ("DB_PORT", "5432"),
            ("DB_DATABASE", "app"),
            ("DB_USERNAME", "app"),
            (dbKey, dbValue));

        var options = ApplicationOptions.FromEnvironment(env);
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => StartAsync(options, includePackages: true));
        Assert.Equal(expected, error.Message);
    }

    [Fact]
    public async Task CodeChangeCanSupplyMissingPasswordBeforeCheck()
    {
        var env = BaseEnv(("APP_ENV", "production"), ("DB_HOST", "primary"), ("DB_PORT", "5432"), ("DB_DATABASE", "app"), ("DB_USERNAME", "app"));
        var options = ApplicationOptions.FromEnvironment(env)
            .Configure(config => config.Settings.Change<PostgresSettings>((pg, _) => pg with { Password = new("from-code") }));

        await StartAsync(options);
    }

    [Fact]
    public async Task ConfigShowDatabaseMasksSecretsAndIgnoresOtherSections()
    {
        var text = await RunConfigShowAsync(
            "\nDB_CONNECTION=pgsql\nDB_HOST=db.internal\nDB_PASSWORD=super-secret-db-pass\n",
            "database");
        Assert.Contains("DB_HOST=db.internal", text, StringComparison.Ordinal);
        Assert.Contains("DB_PASSWORD=***", text, StringComparison.Ordinal);
        Assert.DoesNotContain("super-secret-db-pass", text, StringComparison.Ordinal);
    }

    [Fact]
    public void ConfigRepositoryHasNoDuplicateDatabaseKeys()
    {
        var options = ApplicationOptions.FromEnvironment(BaseEnv(
            ("DB_CONNECTION", "pgsql"),
            ("DB_HOST", "primary"),
            ("DB_DATABASE", "app"),
            ("DB_USERNAME", "app"),
            ("DB_PASSWORD", "secret")));
        var repository = new ConfigRepository(options);

        Assert.False(repository.Has("database.default"));
        Assert.False(repository.Has("database.connections.pgsql.driver"));
        Assert.False(repository.Has("database.connections.pgsql.host"));
    }

    [Fact]
    public async Task ProductionWithoutDefaultDriverRequiresDbConnection()
    {
        var options = ApplicationOptions.FromEnvironment(BaseEnv(("APP_ENV", "production")));
        var services = new ServiceCollection();
        var configuration = new ConfigurationServiceProvider(options);
        configuration.Register(services);
        new DatabaseServiceProvider().Register(services);
        var provider = services.BuildServiceProvider();
        await using var lifetime = provider.ConfigureAwait(false);

        var error = await Assert.ThrowsAsync<InvalidDataException>(() => configuration.BootAsync(provider, Token));
        Assert.Equal("DB_CONNECTION is required.", error.Message);
    }

    [Theory]
    [InlineData("DB_READ_HOSTS", "replica", "DB_READ_HOSTS is not supported by the sqlite database driver.")]
    [InlineData("DB_SSLMODE", "Require", "DB_SSLMODE is not supported by the sqlite database driver.")]
    [InlineData("DB_BUSY_TIMEOUT", "-1", "DB_BUSY_TIMEOUT must be a number from 0 to 3600000.")]
    [InlineData("DB_TIMEOUT", "-1", "DB_TIMEOUT must be a number from 1 to 3600.")]
    [InlineData("DB_JOURNAL_MODE", "slow", "DB_JOURNAL_MODE must be one of: DELETE, TRUNCATE, PERSIST, MEMORY, WAL, OFF.")]
    [InlineData("DB_SYNCHRONOUS", "slow", "DB_SYNCHRONOUS must be one of: OFF, NORMAL, FULL, EXTRA.")]
    public async Task SqliteCheckReportsUnsupportedAndInvalidOptions(string key, string value, string expected)
    {
        var env = BaseEnv(("DB_CONNECTION", "sqlite"), ("DB_DATABASE", ":memory:"), (key, value));
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => StartAsync(env));
        Assert.Equal(expected, error.Message);
    }

    [Fact]
    public async Task ConfigShowAppIgnoresInvalidDatabaseSettingsAndShowDbWorksForSqlite()
    {
        var appText = await RunConfigShowAsync("\nDB_CONNECTION=pgsql\nDB_PORT=invalid\n", "app");
        Assert.Contains("APP_NAME=", appText, StringComparison.Ordinal);

        var dbText = await RunConfigShowAsync(
            "\nDB_CONNECTION=sqlite\nDB_DATABASE=data/app.sqlite\nDB_SQLITE_DIR=data/tenants\n",
            "db");
        Assert.Contains("DB_CONNECTION=sqlite", dbText, StringComparison.Ordinal);
        Assert.Contains("DB_DATABASE=data/app.sqlite", dbText, StringComparison.Ordinal);
        Assert.Contains("DB_SQLITE_DIR=data/tenants", dbText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task TenantConnectionsFollowApplicationDatabaseSettings()
    {
        var options = ApplicationOptions.FromEnvironment(BaseEnv(
            ("DB_CONNECTION", "sqlite"),
            ("DB_DATABASE", "central.sqlite"),
            ("DB_SQLITE_DIR", "custom/tenants")))
            .Configure(config => config.Settings.Change<SqliteSettings>((sqlite, _) => sqlite with { DatabaseDirectory = "code/tenants" }));

        var services = new ServiceCollection();
        new ConfigurationServiceProvider(options).Register(services);
        new DatabaseServiceProvider().Register(services);
        new SqliteDatabaseServiceProvider().Register(services);
        var provider = services.BuildServiceProvider();
        await using var lifetime = provider.ConfigureAwait(false);

        var manager = provider.GetRequiredService<IDatabaseManager>();
        var sqlite = Assert.IsType<SqliteConnectionOptions>(manager.CentralOptions);
        Assert.Equal("code/tenants", sqlite.DatabaseDirectory);
        var connections = new Larasharp.Framework.Tenancy.Databases.TenantConnections(manager, new Larasharp.Framework.Tenancy.TenancyOptions());
        var tenant = new Larasharp.Framework.Tenancy.Tenant(Guid.NewGuid(), "acme", "Acme", "UTC", Larasharp.Framework.Tenancy.TenantStatus.Active, "acme_db");
        var tenantOptions = Assert.IsType<SqliteConnectionOptions>(connections.Settings(tenant));
        Assert.EndsWith(Path.Combine("code", "tenants", "acme_db.sqlite"), Path.GetFullPath(tenantOptions.Database), StringComparison.Ordinal);
    }

    internal static Dictionary<string, string> BaseEnv(params (string Key, string Value)[] overrides)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["APP_NAME"] = "DbTest",
            ["APP_ENV"] = "local",
            ["QUEUE_CONNECTION"] = "sync",
            ["CACHE_STORE"] = "array",
            ["FILESYSTEM_DISK"] = "local",
            ["FILESYSTEM_URL"] = "https://localhost/files/",
            ["FILESYSTEM_KEY"] = new string('a', 64),
            ["LOG_CHANNEL"] = "null",
            ["LOG_STACK"] = "daily",
            ["LOG_LEVEL"] = "info",
            ["LOG_DAILY_DAYS"] = "14",
            ["MAIL_MAILER"] = "log",
            ["RATE_LIMIT_PER_MINUTE"] = "60",
            ["OTEL_ENABLED"] = "false",
            ["OTEL_EXPORTER_OTLP_ENDPOINT"] = "http://localhost:4317",
        };
        foreach (var (key, value) in overrides)
        {
            if (value.Length == 0)
                values.Remove(key);
            else
                values[key] = value;
        }
        return values;
    }

    private static async Task<string> RunConfigShowAsync(string appendEnv, string section)
    {
        using var fixture = new Fixture();
        await File.AppendAllTextAsync(fixture.PathName, appendEnv, Token).ConfigureAwait(false);
        var kernel = Application.Configure().CreateConsole(fixture.Root);
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        using var error = new StringWriter(CultureInfo.InvariantCulture);
        Assert.Equal(0, await kernel.RunAsync(["config:show", section], output, error, input: null, Token).ConfigureAwait(false));
        return output.ToString();
    }

    internal static Task StartAsync(Dictionary<string, string> env, bool includePackages = false) =>
        StartAsync(ApplicationOptions.FromEnvironment(env), includePackages);

    internal static async Task StartAsync(ApplicationOptions options, bool includePackages = false, bool includeAcme = false)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        var configuration = new ConfigurationServiceProvider(options);
        configuration.Register(services);
        new DatabaseServiceProvider().Register(services);
        new PostgresDatabaseServiceProvider().Register(services);
        new SqliteDatabaseServiceProvider().Register(services);
        if (includePackages)
        {
            new Larasharp.Framework.Cache.DatabaseCacheServiceProvider().Register(services);
            new Larasharp.Framework.Queue.DatabaseQueueServiceProvider().Register(services);
        }
        if (includeAcme)
            new AcmeDatabaseServiceProvider(canStart: true).Register(services);

        var provider = services.BuildServiceProvider();
        await using var lifetime = provider.ConfigureAwait(false);
        await configuration.BootAsync(provider, Token).ConfigureAwait(false);
    }
}
