using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Tests.Support.Core;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Larasharp.Tests.Unit.Database.Drivers;

public sealed class SqliteDriverTests
{
    private static readonly SqliteDatabaseDriver Driver = new();

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void ReadsItsSettings()
    {
        var options = Assert.IsType<SqliteConnectionOptions>(Read(
            ("DB_DATABASE", "app.sqlite"), ("DB_SQLITE_DIR", "storage/tenants"), ("DB_JOURNAL_MODE", "delete"), ("DB_SYNCHRONOUS", "full"), ("DB_BUSY_TIMEOUT", "0"), ("DB_FOREIGN_KEYS", "false")));

        Assert.Equal(("reports", "sqlite", "app.sqlite", "/srv/app", "storage/tenants"), (options.Name, options.Driver, options.Database, options.BasePath, options.DatabaseDirectory));
        Assert.Equal(("DELETE", "FULL", 0, false), (options.JournalMode, options.Synchronous, options.BusyTimeoutMilliseconds, options.ForeignKeys));
        Assert.False(options.HasReadReplica);
    }

    [Theory]
    [InlineData("DB_DATABASE", "", "DB_DATABASE is required.")]
    [InlineData("DB_READ_HOSTS", "replica", "DB_READ_HOSTS is not supported by the sqlite database driver.")]
    [InlineData("DB_SSLMODE", "Require", "DB_SSLMODE is not supported by the sqlite database driver.")]
    [InlineData("DB_JOURNAL_MODE", "slow", "DB_JOURNAL_MODE must be one of: DELETE, TRUNCATE, PERSIST, MEMORY, WAL, OFF.")]
    [InlineData("DB_BUSY_TIMEOUT", "-1", "DB_BUSY_TIMEOUT must be a number from 0 to 3600000.")]
    public void NamesTheSettingThatIsWrong(string key, string value, string expected)
    {
        var settings = new Dictionary<string, string>(StringComparer.Ordinal) { ["DB_DATABASE"] = "app.sqlite", [key] = value };

        Assert.Equal(expected, Assert.Throws<InvalidDataException>(() => Driver.ReadSettings(new Env(settings), "reports", "")).Message);
    }

    [Fact]
    public async Task CreatesAndRecognizesAnotherFile()
    {
        using var workspace = new TempWorkspace();
        var central = new SqliteConnectionOptions("central", workspace.PathOf("app.sqlite")) { JournalMode = "DELETE" };
        var target = new DatabaseTarget(workspace.PathOf("shop_1.sqlite"));
        var options = Assert.IsType<SqliteConnectionOptions>(Driver.ForDatabase(central, target));
        Assert.Equal((target.Database, "DELETE"), (options.Database, options.JournalMode));

        var source = Driver.CreateDataSource(options);
        await using (source.ConfigureAwait(true))
        {
            var missing = await Assert.ThrowsAsync<FileNotFoundException>(async () => await source.OpenConnectionAsync(Token).ConfigureAwait(true)).ConfigureAwait(true);
            Assert.True(Driver.IsMissingDatabase(missing, target.Database));
            Assert.True(Driver.IsMissingDatabase(missing, "shop_1"));
            Assert.False(Driver.IsMissingDatabase(missing, "shop"));
            Assert.False(Driver.IsMissingDatabase(missing, "shop_10"));
        }

        await Driver.CreateIfMissingAsync(central, target, Token);
        await Driver.CreateIfMissingAsync(central, target, Token);
        Assert.True(File.Exists(target.Database));
        Assert.False(File.Exists(central.Database));
    }

    /// <summary>A connection string wins over every other value, so a tenant would open the central file when it did not change.</summary>
    [Fact]
    public void AnotherFileIsInsideTheConnectionString()
    {
        var central = SqliteConnectionOptions.FromConnectionString("central", "Data Source=/srv/app.sqlite;Foreign Keys=False");

        var options = (SqliteConnectionOptions)Driver.ForDatabase(central, new DatabaseTarget("/srv/shop_1.sqlite"));

        Assert.Equal("Data Source=/srv/shop_1.sqlite;Foreign Keys=False", options.ConnectionString);
    }

    [Fact]
    public void PlainDatabaseNameResolvesInsideDatabaseDirectory()
    {
        var central = new SqliteConnectionOptions("central", "app.sqlite") { BasePath = "/srv/app", DatabaseDirectory = "storage/tenants" };

        var options = (SqliteConnectionOptions)Driver.ForDatabase(central, new DatabaseTarget("app_12"));

        Assert.Equal(Path.Combine("/srv/app", "storage/tenants", "app_12.sqlite"), options.Database);
        Assert.False(Driver.IsMissingDatabase(new FileNotFoundException("SQLite database file 'app_123.sqlite' does not exist."), "app_12"));
        Assert.False(Driver.IsMissingDatabase(new FileNotFoundException("SQLite database file 'my_app_12.sqlite' does not exist."), "app_12"));
        Assert.False(Driver.IsMissingDatabase(new FileNotFoundException("SQLite database file 'app_12.sqlite' does not exist."), "12"));
        Assert.True(Driver.IsMissingDatabase(new FileNotFoundException("SQLite database file 'app_12.sqlite' does not exist."), "app_12"));
        Assert.True(Driver.IsMissingDatabase(new FileNotFoundException("SQLite database file 'bob's/app_12.sqlite' does not exist."), "app_12"));
        Assert.False(Driver.IsMissingDatabase(new FileNotFoundException("SQLite database file 'bob's/my_app_12.sqlite' does not exist."), "app_12"));
    }

    [Fact]
    public async Task UnreadableFolderIsNotReportedAsMissingDatabase()
    {
        if (OperatingSystem.IsWindows())
            return;
        using var workspace = new TempWorkspace();
        var folder = workspace.CreateSubdirectory("locked");
        var file = Path.Combine(folder, "app.sqlite");
        var options = new SqliteConnectionOptions("default", file);
        await Driver.CreateIfMissingAsync(options, new DatabaseTarget(file), Token).ConfigureAwait(true);

        File.SetUnixFileMode(folder, UnixFileMode.None);
        try
        {
            var source = Driver.CreateDataSource(options);
            await using (source.ConfigureAwait(true))
            {
                var error = await Assert.ThrowsAsync<SqliteException>(async () => await source.OpenConnectionAsync(Token).ConfigureAwait(true)).ConfigureAwait(true);
                Assert.False(Driver.IsMissingDatabase(error, file));
            }
        }
        finally
        {
            File.SetUnixFileMode(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    [Fact]
    public void WritesOutsideATransactionGetAFileBesideTheCentralOne()
    {
        using var workspace = new TempWorkspace();
        var file = new SqliteConnectionOptions("default", "data/app.sqlite") { BasePath = workspace.Root };
        var memory = new SqliteConnectionOptions("default", ":memory:");

        var beside = (SqliteConnectionOptions)Driver.OutsideTransactions(file, "cache");
        Assert.Equal(("default:cache", "app.cache.sqlite"), (beside.Name, Path.GetFileName(beside.Database)));
        Assert.Equal("data", Path.GetFileName(Path.GetDirectoryName(beside.Database)));
        Assert.Equal(memory with { Name = "default:cache" }, Driver.OutsideTransactions(memory, "cache"));
        Assert.Equal((StoreReach.Machine, StoreReach.Process), (Driver.ReachOf(file), Driver.ReachOf(memory)));
        Assert.True(Driver.BlocksThreads);
        Assert.False(Driver.FailedStatementAbortsTransaction);
    }

    [Theory]
    [InlineData(typeof(long), typeof(int), true)]
    [InlineData(typeof(string), typeof(DateTimeOffset), true)]
    [InlineData(typeof(double), typeof(decimal), true)]
    [InlineData(typeof(string), typeof(int), false)]
    public void KnowsWhichTypeAColumnCanFill(Type actual, Type expected, bool fits)
    {
        ArgumentNullException.ThrowIfNull(actual);
        ArgumentNullException.ThrowIfNull(expected);
        Assert.Equal(
            fits ? null : $"Column 'created' expected {expected.Name}, got {actual.Name}.",
            Driver.ColumnProblem(new StubColumn("created", actual, "ANY"), expected));
        Assert.StartsWith(
            "SQLite SchemaOnly metadata does not report a declared type",
            Driver.ColumnProblem(new StubColumn("created", actual, "ANY", table: null), null),
            StringComparison.Ordinal);
    }

    [Fact]
    public void RefusesTheSettingsOfAnotherDriver()
    {
        var error = Assert.Throws<ArgumentException>(() => Driver.CreateDataSource(PostgresConnectionOptions.FromConnectionString("reports", "Host=primary")));

        Assert.StartsWith("The connection 'reports' has no settings for the SQLite driver.", error.Message, StringComparison.Ordinal);
    }

    private static DatabaseConnectionOptions Read(params (string Key, string Value)[] settings) => Driver.ReadSettings(
        new Env(settings.ToDictionary(static setting => setting.Key, static setting => setting.Value, StringComparer.Ordinal)), "reports", "/srv/app");
}
