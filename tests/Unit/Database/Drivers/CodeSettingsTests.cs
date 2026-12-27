using Larasharp.Framework.Configuration;
using Larasharp.Framework.Console;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Support;
using Larasharp.Tests.Support.Database;
using Xunit;

namespace Larasharp.Tests.Unit.Database.Drivers;

/// <summary>The limits of the environment variables protect against typing errors, so they do not apply to a value that code sets.</summary>
public sealed class CodeSettingsTests
{
    private const string Postgres = "DB_CONNECTION=pgsql\nDB_HOST=primary\nDB_DATABASE=app\nDB_USERNAME=app\nDB_PASSWORD=secret\n";
    private const string Sqlite = "DB_CONNECTION=sqlite\nDB_DATABASE=app.sqlite\n";

    [Fact]
    public async Task PostgresTakesTheValuesOfCodeAsTheyAre()
    {
        var settings = Assert.IsType<PostgresConnectionOptions>(await ReadAsync(Postgres, static database => database with
        {
            CommandTimeoutSeconds = 7200,
            MaxPoolSize = 20000,
            Username = " app ",
            Password = new Secret(" pad ed "),
            Port = 0,
        }));
        Assert.Equal((7200, 20000, " app ", " pad ed ", 0),
            (settings.CommandTimeoutSeconds, settings.MaxPoolSize, settings.Username, settings.Password.Reveal(), settings.Port));
        Assert.Equal(("default", "primary", "app"), (settings.Name, settings.Host, settings.Database));
    }

    [Fact]
    public async Task SqliteTakesTheValuesOfCodeAsTheyAre()
    {
        var settings = Assert.IsType<SqliteConnectionOptions>(await ReadAsync(Sqlite, static database => database with
        {
            CommandTimeoutSeconds = 7200,
            BusyTimeoutMilliseconds = 4_000_000,
            BasePath = null,
        }));
        Assert.Equal((7200, 4_000_000, "app.sqlite"), (settings.CommandTimeoutSeconds, settings.BusyTimeoutMilliseconds, settings.Database));
        Assert.Equal(Directory.GetCurrentDirectory(), settings.BasePath);
    }

    [Theory]
    [InlineData(Postgres, "DB_TIMEOUT=7200")]
    [InlineData(Postgres, "DB_MAX_POOL_SIZE=20000")]
    [InlineData(Postgres, "DB_PORT=0")]
    [InlineData(Sqlite, "DB_BUSY_TIMEOUT=4000000")]
    public void TheEnvironmentKeepsItsLimits(string environment, string setting)
    {
        ArgumentNullException.ThrowIfNull(setting);
        var error = Assert.Throws<InvalidDataException>(() => Load(environment + setting));
        Assert.Contains(setting.Split('=')[0], error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ADriverThatReadsOnlyTheEnvironmentSeesTheValuesOfCodeThere()
    {
        var driver = new RecordingDriver();
        await ReadAsync("DB_CONNECTION=recording\nDB_HOST=primary\nRECORDING_KEY=own\n", static database => database with { Host = "other" }, driver);
        Assert.Equal(("other", "own"), driver.Seen);
    }

    /// <summary>Gives the settings of the sample file with other values on top.</summary>
    internal static ApplicationOptions Load(string environment) => ApplicationOptions.LoadLocalDefaults(
        ProjectRoot.Find(AppContext.BaseDirectory),
        environment.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(static line => line.Split('=', 2))
            .ToDictionary(static pair => pair[0], static pair => pair[1], StringComparer.Ordinal));

    private static async Task<DatabaseConnectionOptions> ReadAsync(
        string environment, Func<DatabaseOptions, DatabaseOptions> change, IDatabaseDriver? driver = null)
    {
        var options = Load(environment).Configure(config => config.Database = change(config.Database));
        var services = new ServiceCollection();
        new DatabaseServiceProvider(options).Register(services);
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
