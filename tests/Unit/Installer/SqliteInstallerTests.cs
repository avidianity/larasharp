using Larasharp.App.Bootstrap;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Installer;
using Larasharp.Tests.Support.Core;
using Xunit;

namespace Larasharp.Tests.Unit.Installer;

public sealed class SqliteInstallerTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public void AllowsDatabaseCacheAndRejectsDatabaseQueueWithSqlite()
    {
        var result = InstallerParser.Parse(["new", "DemoApp", "--database", "sqlite", "--cache", "database"]);
        Assert.Equal("database", result.Options.Cache);

        var queueError = Assert.Throws<InvalidDataException>(() =>
            InstallerParser.Parse(["new", "DemoApp", "--database", "sqlite", "--queue", "database"]));
        Assert.Contains("sqlite", queueError.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ScaffoldsMigratesBootsAndQueriesSqliteApplication()
    {
        using var workspace = new TempWorkspace();
        var appDir = Path.Combine(workspace.Root, "SqliteDemo");
        await ProjectScaffolder.ScaffoldAsync(appDir, "SqliteDemo", new InstallerOptions
        {
            Target = "SqliteDemo",
            Database = "sqlite",
            Cache = "database",
            NoInteraction = true,
            NoInstall = true,
        });

        var env = await File.ReadAllTextAsync(Path.Combine(appDir, ".env"), Token);
        Assert.Equal(1, env.Split("DB_CONNECTION=sqlite", StringSplitOptions.None).Length - 1);
        Assert.Contains("DB_DATABASE=database/database.sqlite", env, StringComparison.Ordinal);
        Assert.DoesNotContain("\nDB_HOST=", env, StringComparison.Ordinal);
        Assert.DoesNotContain("\nDB_PASSWORD=", env, StringComparison.Ordinal);

        var migrations = Directory.GetFiles(Path.Combine(appDir, "database", "migrations", "sqlite"), "*.sql");
        Assert.Single(migrations);
        Assert.EndsWith("20260101000000_sqlite_starter.sql", migrations[0], StringComparison.Ordinal);
        Assert.False(Directory.Exists(Path.Combine(appDir, "database", "migrations", "pgsql")));

        // Migrate the scaffolded SQLite workspace via the framework console kernel.
        var definition = Application.Configure();
        var kernel = definition.CreateConsole(appDir);
        using var migrateOut = new StringWriter();
        using var migrateErr = new StringWriter();
        Assert.Equal(0, await kernel.RunAsync(["migrate"], migrateOut, migrateErr));
        Assert.Contains("20260101000000_sqlite_starter.sql 1", migrateOut.ToString(), StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(appDir, "database", "database.sqlite")));

        // Boot the host against the scaffolded workspace and query the migrated table.
        var hostExit = await definition.RunConsoleHostAsync(appDir, async (services, ct) =>
        {
            var db = services.GetRequiredService<IDatabaseConnection>();
            Assert.Equal("sqlite", db.Driver.Name);
            await db.ExecuteAsync(
                $"INSERT INTO security_audit (actor, request_id, event, succeeded) VALUES ({"tester"}, {"req-1"}, {"auth.login"}, {true})",
                ct).ConfigureAwait(false);
            var count = await db.ScalarAsync<int>(SqlQuery.Raw("SELECT COUNT(*) FROM security_audit"), ct).ConfigureAwait(false);
            Assert.Equal(1, count);
            var cache = services.GetRequiredService<Larasharp.Framework.Cache.CacheManager>().Store();
            await cache.PutAsync("demo", "value", TimeSpan.FromMinutes(1)).ConfigureAwait(false);
            Assert.Equal("value", await cache.GetAsync("demo").ConfigureAwait(false));
            return 0;
        }, Token);
        Assert.Equal(0, hostExit);
        Assert.True(File.Exists(Path.Combine(appDir, "database", "database.cache.sqlite")));
    }
}
