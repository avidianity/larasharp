using Larasharp.Framework.Configuration;
using Larasharp.Framework.Console;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Support;
using Larasharp.Tests.Support.Database;
using Xunit;

namespace Larasharp.Tests.Unit.Database.Drivers;

/// <summary>Verifies that driver settings honor code overrides and enforce environment ranges in Check.</summary>
public sealed class CodeSettingsTests
{
    private const string Postgres = "DB_CONNECTION=pgsql\nDB_HOST=primary\nDB_DATABASE=app\nDB_USERNAME=app\nDB_PASSWORD=secret\n";
    private const string Sqlite = "DB_CONNECTION=sqlite\nDB_DATABASE=app.sqlite\n";

    [Fact]
    public async Task PostgresUsesValuesChangedInCode()
    {
        var settings = Assert.IsType<PostgresConnectionOptions>(await ReadAsync(Postgres, static store =>
            store.Change<PostgresSettings>((pg, _) => pg with
            {
                CommandTimeoutSeconds = 120,
                MaxPoolSize = 50,
                Username = " app ",
                Password = new Secret(" pad ed "),
                Port = 5433,
            })));
        Assert.Equal((120, 50, " app ", " pad ed ", 5433),
            (settings.CommandTimeoutSeconds, settings.MaxPoolSize, settings.Username, settings.Password.Reveal(), settings.Port));
        Assert.Equal(("default", "primary", "app"), (settings.Name, settings.Host, settings.Database));
    }

    [Fact]
    public async Task SqliteUsesValuesChangedInCode()
    {
        var settings = Assert.IsType<SqliteConnectionOptions>(await ReadAsync(Sqlite, static store =>
            store.Change<SqliteSettings>((sqlite, _) => sqlite with
            {
                CommandTimeoutSeconds = 120,
                BusyTimeoutMilliseconds = 5000,
                BasePath = null,
            })));
        Assert.Equal((120, 5000, "app.sqlite"), (settings.CommandTimeoutSeconds, settings.BusyTimeoutMilliseconds, settings.Database));
        Assert.Equal(ProjectRoot.Find(AppContext.BaseDirectory), settings.BasePath);
    }

    [Theory]
    [InlineData(Postgres, "DB_TIMEOUT=7200")]
    [InlineData(Postgres, "DB_MAX_POOL_SIZE=20000")]
    [InlineData(Postgres, "DB_PORT=0")]
    [InlineData(Sqlite, "DB_BUSY_TIMEOUT=4000000")]
    public async Task CheckEnforcesLimitsOnEnvironmentValues(string environment, string setting)
    {
        ArgumentNullException.ThrowIfNull(setting);
        var options = Load(environment + setting);
        var services = new ServiceCollection();
        var configuration = new ConfigurationServiceProvider(options);
        configuration.Register(services);
        new DatabaseServiceProvider().Register(services);
        new PostgresDatabaseServiceProvider().Register(services);
        new SqliteDatabaseServiceProvider().Register(services);
        await using var provider = services.BuildServiceProvider();
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => configuration.BootAsync(provider, TestContext.Current.CancellationToken));
        Assert.Contains(setting.Split('=')[0], error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ADriverThatReadsOnlyTheEnvironmentSeesItsOwnVariables()
    {
        var driver = new RecordingDriver();
        await ReadAsync("DB_CONNECTION=recording\nDB_HOST=primary\nRECORDING_KEY=own\n", static _ => { }, driver);
        Assert.Equal(("primary", "own"), driver.Seen);
    }

    /// <summary>Gives the settings of the sample file with other values on top.</summary>
    internal static ApplicationOptions Load(string environment) => ApplicationOptions.LoadLocalDefaults(
        ProjectRoot.Find(AppContext.BaseDirectory),
        environment.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(static line => line.Split('=', 2))
            .ToDictionary(static pair => pair[0], static pair => pair[1], StringComparer.Ordinal));

    private static async Task<DatabaseConnectionOptions> ReadAsync(
        string environment, Action<SettingsStore> change, IDatabaseDriver? driver = null)
    {
        var options = Load(environment).Configure(config => change(config.Settings));
        var services = new ServiceCollection();
        new ConfigurationServiceProvider(options).Register(services);
        new DatabaseServiceProvider().Register(services);
        new PostgresDatabaseServiceProvider().Register(services);
        new SqliteDatabaseServiceProvider().Register(services);
        if (driver is not null)
            services.AddKeyedSingleton<IDatabaseDriver>(driver.Name, driver);
        var provider = services.BuildServiceProvider();
        await using var lifetime = provider.ConfigureAwait(false);
        return provider.GetRequiredService<IDatabaseManager>().CentralOptions;
    }

    private sealed class RecordingDriver() : DelegatingDatabaseDriver(new FakeDbDataSource.FakeDriver(static (_, _) => new FakeDbDataSource("central")), "recording")
    {
        public (string? Host, string? Own) Seen { get; private set; }

        public override DatabaseConnectionOptions ReadSettings(Env env, string connection, string basePath)
        {
            ArgumentNullException.ThrowIfNull(env);
            Seen = (env.OptionalString("DB_HOST"), env.OptionalString("RECORDING_KEY"));
            return base.ReadSettings(env, connection, basePath);
        }
    }
}
