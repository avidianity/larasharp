using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Support;
using Npgsql;
using Xunit;

namespace Larasharp.Tests.Unit.Database.Drivers;

public sealed class PostgresDriverTests
{
    private static readonly PostgresDatabaseDriver Driver = new();

    private static PostgresConnectionOptions Central { get; } = new("central", "primary", 5432, "shop", "app", new Secret("app-pass"))
    {
        ReadHosts = ["replica"],
        MaxPoolSize = 20,
    };

    [Fact]
    public void ReadsItsSettings()
    {
        var options = Read(
            ("DB_HOST", "primary"), ("DB_PORT", "5432"), ("DB_DATABASE", "shop"), ("DB_USERNAME", "app"), ("DB_PASSWORD", "app-pass"),
            ("DB_READ_HOSTS", "one, two"), ("DB_STICKY", "false"), ("DB_SSLMODE", "Require"), ("DB_TIMEOUT", "15"), ("DB_MAX_POOL_SIZE", "30"));

        Assert.Equal(("reports", "pgsql", "primary", 5432, "shop", "app"), (options.Name, options.Driver, options.Host, options.Port, options.Database, options.Username));
        Assert.Equal(["one", "two"], options.ReadHosts);
        Assert.True(options.HasReadReplica);
        Assert.False(options.Sticky);
        var write = new NpgsqlConnectionStringBuilder(options.BuildConnectionString(readOnly: false));
        Assert.Equal((SslMode.Require, 15, 30, "app-pass"), (write.SslMode, write.CommandTimeout, write.MaxPoolSize, write.Password));
        Assert.Equal("one,two", new NpgsqlConnectionStringBuilder(options.BuildConnectionString(readOnly: true)).Host);
    }

    [Theory]
    [InlineData("DB_HOST", null, "DB_HOST is required.")]
    [InlineData("DB_DATABASE", null, "DB_DATABASE is required.")]
    [InlineData("DB_USERNAME", null, "DB_USERNAME is required.")]
    [InlineData("DB_PASSWORD", null, "DB_PASSWORD is required.")]
    [InlineData("DB_PASSWORD", "change-me", "DB_PASSWORD still has the value of the example file.")]
    [InlineData("DB_PORT", null, "DB_PORT is required.")]
    [InlineData("DB_PORT", "70000", "DB_PORT must be a number from 1 to 65535.")]
    [InlineData("DB_TIMEOUT", "-1", "DB_TIMEOUT must be a number from 1 to 3600.")]
    public void NamesTheSettingThatIsWrong(string key, string? value, string expected)
    {
        var settings = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["DB_HOST"] = "primary", ["DB_PORT"] = "5432", ["DB_DATABASE"] = "shop", ["DB_USERNAME"] = "app", ["DB_PASSWORD"] = "app-pass", [key] = value ?? "",
        };

        var error = Assert.Throws<InvalidDataException>(() => Driver.ReadSettings(new Env(settings), "reports", ""));

        Assert.Equal(expected, error.Message);
        Assert.DoesNotContain("app-pass", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void AnotherDatabaseOnTheCentralServerKeepsTheReadServers()
    {
        var target = Open(Central, new DatabaseTarget("shop_1", MaxPoolSize: 5));

        Assert.Equal(("primary", 5432, "shop_1", "app", 5), (target.Host, target.Port, target.Database, target.Username, target.MaxPoolSize));
        Assert.Equal(["replica"], target.ReadHosts);
    }

    [Fact]
    public void AnotherServerHasNoReadServers()
    {
        var target = Open(Central, new DatabaseTarget("shop_1", "tenants", 6432, "tenant", new Secret("tenant-pass")));

        Assert.Equal(("tenants", 6432, "tenant", "tenant-pass"), (target.Host, target.Port, target.Username, target.Password.Reveal()));
        Assert.False(target.HasReadReplica);
    }

    /// <summary>A connection string wins over every other value, so a tenant would open the central database when it did not change.</summary>
    [Fact]
    public void AnotherDatabaseIsInsideTheConnectionStrings()
    {
        var central = PostgresConnectionOptions.FromConnectionString(
            "central", "Host=primary;Database=shop;Username=app;SSL Mode=Require", "Host=replica;Database=shop;Username=reader");

        var same = Open(central, new DatabaseTarget("shop_1"));
        var write = new NpgsqlConnectionStringBuilder(same.BuildConnectionString(readOnly: false));
        Assert.Equal(("primary", "shop_1", "app", SslMode.Require), (write.Host, write.Database, write.Username, write.SslMode));
        var read = new NpgsqlConnectionStringBuilder(same.BuildConnectionString(readOnly: true));
        Assert.Equal(("replica", "shop_1", "reader"), (read.Host, read.Database, read.Username));

        var other = Open(central, new DatabaseTarget("shop_1", "tenants"));
        Assert.Equal("tenants", new NpgsqlConnectionStringBuilder(other.BuildConnectionString(readOnly: false)).Host);
        Assert.Null(other.ReadConnectionString);
    }

    [Theory]
    [InlineData("database \"shop_1\" does not exist", true)]
    [InlineData("Datenbank »shop_1« existiert nicht", true)]
    [InlineData("la base de données « shop_1 » n'existe pas", true)]
    [InlineData("database \"shop_10\" does not exist", false)]
    [InlineData("database \"my_shop_1\" does not exist", false)]
    public void MissingDatabaseHasExactlyTheAskedName(string text, bool expected)
    {
        Assert.Equal(expected, Driver.IsMissingDatabase(new PostgresException(text, "FATAL", "FATAL", PostgresErrorCodes.InvalidCatalogName), "shop_1"));
        Assert.False(Driver.IsMissingDatabase(new PostgresException(text, "FATAL", "FATAL", PostgresErrorCodes.InvalidPassword), "shop_1"));
        Assert.False(Driver.IsMissingDatabase(new InvalidOperationException(text), "shop_1"));
    }

    [Fact]
    public void EveryServerReachesItAndWritesNeedNoSecondDatabase()
    {
        Assert.Equal(StoreReach.Everywhere, Driver.ReachOf(Central));
        Assert.False(((IDatabaseDriver)Driver).BlocksThreads);
        var outside = Assert.IsType<PostgresConnectionOptions>(Driver.OutsideTransactions(Central, "cache"));
        var pool = new Npgsql.NpgsqlConnectionStringBuilder(outside.ConnectionString);
        Assert.Equal(Central.Database, pool.Database);
        Assert.Equal(Central.Host, pool.Host);
        Assert.False(outside.HasReadReplica);
        Assert.Equal(4, pool.MaxPoolSize);
        Assert.Equal(0, pool.MinPoolSize);
        Assert.True(Driver.FailedStatementAbortsTransaction);
    }

    [Theory]
    [InlineData(typeof(string), "text", typeof(Ulid), true)]
    [InlineData(typeof(string), "text", typeof(int), false)]
    [InlineData(typeof(DateTime), "timestamp with time zone", typeof(DateTimeOffset), true)]
    [InlineData(typeof(DateTime), "timestamp without time zone", typeof(DateTimeOffset), false)]
    [InlineData(typeof(DateTime), "date", typeof(DateOnly), true)]
    [InlineData(typeof(TimeSpan), "time without time zone", typeof(TimeOnly), true)]
    [InlineData(typeof(long), "bigint", typeof(int), false)]
    public void KnowsWhichTypeAColumnCanFill(Type actual, string type, Type expected, bool fits)
    {
        ArgumentNullException.ThrowIfNull(actual);
        ArgumentNullException.ThrowIfNull(expected);
        var column = new StubColumn("created", actual, type);

        Assert.Equal(fits ? null : $"Column 'created' expected {expected.Name}, got {actual.Name}.", Driver.ColumnProblem(column, expected));
        Assert.Null(Driver.ColumnProblem(column, null));
    }

    [Fact]
    public void RefusesTheSettingsOfAnotherDriver()
    {
        var error = Assert.Throws<ArgumentException>(() => Driver.CreateDataSource(new SqliteConnectionOptions("reports", ":memory:")));

        Assert.StartsWith("The connection 'reports' has no settings for the PostgreSQL driver.", error.Message, StringComparison.Ordinal);
    }

    private static PostgresConnectionOptions Open(PostgresConnectionOptions central, DatabaseTarget target) =>
        Assert.IsType<PostgresConnectionOptions>(Driver.ForDatabase(central, target));

    private static PostgresConnectionOptions Read(params (string Key, string Value)[] settings) =>
        Assert.IsType<PostgresConnectionOptions>(
            Driver.ReadSettings(new Env(settings.ToDictionary(static setting => setting.Key, static setting => setting.Value, StringComparer.Ordinal)), "reports", ""));
}
