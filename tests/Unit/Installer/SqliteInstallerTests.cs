using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Locks;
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
    public void AllowsDatabaseCacheAndQueueWithSqlite()
    {
        var result = InstallerParser.Parse(["new", "DemoApp", "--database", "sqlite", "--cache", "database"]);
        Assert.Equal("database", result.Options.Cache);

        var options = InstallerParser.Parse(["new", "DemoApp", "--database", "sqlite", "--queue", "database"]);
        Assert.Equal("database", options.Options.Queue);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ScaffoldsMigratesBootsAndQueriesSqliteApplication(bool databaseCache)
    {
        using var workspace = new TempWorkspace();
        var appDir = Path.Combine(workspace.Root, "SqliteDemo");
        await ProjectScaffolder.ScaffoldAsync(appDir, "SqliteDemo", new InstallerOptions
        {
            Target = "SqliteDemo",
            Database = "sqlite",
            Cache = databaseCache ? "database" : new InstallerOptions().Cache,
            NoInteraction = true,
            NoInstall = true,
        });

        var env = await File.ReadAllTextAsync(Path.Combine(appDir, ".env"), Token);
        Assert.Contains("QUEUE_CONNECTION=sync", env, StringComparison.Ordinal);
        if (!databaseCache)
            Assert.Contains("CACHE_STORE=array", env, StringComparison.Ordinal);
        Assert.Equal(1, env.Split("DB_CONNECTION=sqlite", StringSplitOptions.None).Length - 1);
        Assert.Contains("DB_DATABASE=database/database.sqlite", env, StringComparison.Ordinal);
        Assert.DoesNotContain("\nDB_HOST=", env, StringComparison.Ordinal);
        Assert.DoesNotContain("\nDB_PASSWORD=", env, StringComparison.Ordinal);

        var databaseConfig = await File.ReadAllTextAsync(Path.Combine(appDir, "config", "DatabaseConfig.cs"), Token);
        Assert.Contains("env.String(\"DB_CONNECTION\", \"sqlite\")", databaseConfig, StringComparison.Ordinal);
        Assert.DoesNotContain("\"pgsql\"", databaseConfig, StringComparison.Ordinal);

        var migrations = Directory.GetFiles(Path.Combine(appDir, "database", "migrations", "sqlite"), "*.sql");
        Assert.Equal(["20260101000000_sqlite_starter.sql", "20260101000001_jobs.sql"], migrations.Select(Path.GetFileName).Order(StringComparer.Ordinal));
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
            var locks = Assert.IsType<DatabaseAtomicStore>(services.GetRequiredService<IAtomicStore>());
            Assert.True(await locks.LockAsync("installer", "owner", TimeSpan.FromMinutes(1), ct).ConfigureAwait(false));
            var driver = services.GetRequiredService<QueueManager>().Connection("database").Driver;
            var job = new JobPayload { Id = Guid.NewGuid(), Job = "demo", Data = "{}" };
            await driver.PushAsync(job, TimeSpan.Zero, ct).ConfigureAwait(false);
            var claimed = await driver.PopAsync(["default"], TimeSpan.FromMinutes(1), ct).ConfigureAwait(false);
            Assert.NotNull(claimed);
            Assert.Equal(job.Id, claimed.Payload.Id);
            Assert.True(await driver.DeleteOwnedAsync(claimed, ct).ConfigureAwait(false));
            await db.ExecuteAsync(
                $"INSERT INTO security_audit (actor, request_id, event, succeeded) VALUES ({"tester"}, {"req-1"}, {"auth.login"}, {true})",
                ct).ConfigureAwait(false);
            var count = await db.ScalarAsync<int>(SqlQuery.Raw("SELECT COUNT(*) FROM security_audit"), ct).ConfigureAwait(false);
            Assert.Equal(1, count);
            var cache = services.GetRequiredService<Larasharp.Framework.Cache.CacheManager>().Store();
            await cache.PutAsync("demo", "value", TimeSpan.FromMinutes(1), ct).ConfigureAwait(false);
            Assert.Equal("value", await cache.GetAsync("demo", ct).ConfigureAwait(false));
            return 0;
        }, Token);
        Assert.Equal(0, hostExit);
        if (databaseCache)
            Assert.True(File.Exists(Path.Combine(appDir, "database", "database.cache.sqlite")));
    }
}
