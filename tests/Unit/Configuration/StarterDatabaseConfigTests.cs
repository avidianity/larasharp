using Larasharp.App.Config;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database;
using Xunit;

namespace Larasharp.Tests.Unit.Configuration;

/// <summary>Verifies that the configuration file of a new application keeps every database setting.</summary>
public sealed class StarterDatabaseConfigTests
{
    [Fact]
    public void KeepsEveryPostgresSetting()
    {
        var store = Configure(
            "DB_CONNECTION=pgsql DB_HOST=db.test DB_PORT=6543 DB_DATABASE=app DB_USERNAME=user DB_PASSWORD=pass",
            "DB_READ_HOSTS=a.test,b.test DB_STICKY=false DB_SSLMODE=Require DB_TIMEOUT=7 DB_MAX_POOL_SIZE=8 DB_REQUIRE_HISTORY_TRIGGERS=false");

        var database = store.Get<DatabaseOptions>();
        var postgres = store.Get<PostgresSettings>();
        Assert.Equal(("pgsql", false), (database.Driver, database.RequireHistoryTriggers));
        Assert.Equal(("db.test", 6543, "app", "user", "pass"), (postgres.Host, postgres.Port, postgres.Database, postgres.Username, postgres.Password.Reveal()));
        Assert.Equal(["a.test", "b.test"], postgres.ReadHosts);
        Assert.Equal((false, "Require", 7, 8), (postgres.Sticky, postgres.SslMode, postgres.CommandTimeoutSeconds, postgres.MaxPoolSize));
    }

    [Fact]
    public void KeepsEverySqliteSetting()
    {
        var store = Configure(
            "DB_CONNECTION=sqlite DB_DATABASE=data/app.sqlite DB_FOREIGN_KEYS=false DB_BUSY_TIMEOUT=9",
            "DB_JOURNAL_MODE=DELETE DB_SYNCHRONOUS=FULL DB_SQLITE_DIR=data/customers");

        var database = store.Get<DatabaseOptions>();
        var sqlite = store.Get<SqliteSettings>();
        Assert.Equal("sqlite", database.Driver);
        Assert.Equal(("data/app.sqlite", false, 9, "DELETE", "FULL", "data/customers"),
            (sqlite.Database, sqlite.ForeignKeys, sqlite.BusyTimeoutMilliseconds, sqlite.JournalMode, sqlite.Synchronous, sqlite.DatabaseDirectory));
    }

    private static SettingsStore Configure(string connection, string options)
    {
        var environment = $"{connection} {options}".Split(' ').Select(pair => pair.Split('=')).ToDictionary(pair => pair[0], pair => pair[1]);
        var store = new SettingsStore(environment);
        DatabaseConfig.Configure(store);
        return store;
    }
}
