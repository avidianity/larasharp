using Larasharp.Tests.Support.Bootstrap;
using Larasharp.Tests.Support.Database;
using Npgsql;
using System.Globalization;
using Xunit;

namespace Larasharp.Tests.Integration.Cache;

[Trait("Category", "Integration")]
public sealed class CacheStartupTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact(Skip = "Requires disposable service", SkipUnless = nameof(CacheTests.DatabaseEnabled), SkipType = typeof(CacheTests))]
    public Task AboutLeavesEmptyDatabaseUntouched() => TemplateDatabase.RunFreshAsync(
        Environment.GetEnvironmentVariable("DRIVER_POSTGRES")!, async database =>
        {
            var result = await RunAsync(database, ["about", "--only=environment"]).ConfigureAwait(true);
            Assert.Equal(0, result.Exit);
            Assert.Contains("maintenance: up", result.Output, StringComparison.Ordinal);
            var connection = new NpgsqlConnection(database);
            await using var lifetime = connection.ConfigureAwait(true);
            await connection.OpenAsync(Token).ConfigureAwait(true);
            using var command = connection.CreateCommand();
            command.CommandText = "select count(*) from pg_namespace where nspname = 'framework'";
            Assert.Equal(0L, await command.ExecuteScalarAsync(Token).ConfigureAwait(true));
        }, Token);

    [Fact(Skip = "Requires disposable service", SkipUnless = nameof(CacheTests.DatabaseEnabled), SkipType = typeof(CacheTests))]
    public async Task WrongPasswordReachesTheStartupCheck()
    {
        var database = new NpgsqlConnectionStringBuilder(Environment.GetEnvironmentVariable("DRIVER_POSTGRES")!)
        {
            Password = Guid.NewGuid().ToString("N"),
        };
        var result = await RunAsync(database.ConnectionString, ["serve", "--urls=http://127.0.0.1:0"]);
        Assert.NotEqual(0, result.Exit);
        var output = result.Output + result.Error;
        Assert.Contains("Startup checks failed", output, StringComparison.Ordinal);
        Assert.Contains("The server refused the login", output, StringComparison.Ordinal);
        Assert.DoesNotContain(database.Password!, output, StringComparison.Ordinal);
        Assert.DoesNotContain("   at ", output, StringComparison.Ordinal);
    }

    [Fact(Skip = "Requires disposable service", SkipUnless = nameof(CacheTests.DatabaseEnabled), SkipType = typeof(CacheTests))]
    public Task PublishAndMigrateRepairAnEmptyDatabase() => TemplateDatabase.RunFreshAsync(
        Environment.GetEnvironmentVariable("DRIVER_POSTGRES")!, async database =>
        {
            var workspace = RuntimeProcess.CreateWorkspace("cache migrations ");
            try
            {
                Configure(workspace, database);
                await File.WriteAllTextAsync(Path.Combine(workspace.CreateSubdirectory("app").FullName, "Shop.App.csproj"), "<Project />", Token).ConfigureAwait(true);
                var migrations = workspace.CreateSubdirectory("database/migrations/pgsql");
                const string history = "20260101000000_history.sql";
                File.Copy(Path.Combine(AppContext.BaseDirectory, "database", "migrations", "pgsql", history), Path.Combine(migrations.FullName, history));
                Task<(int Exit, string Output, string Error)> Run(params string[] command) =>
                    RuntimeProcess.ExecuteStreamsAsync(workspace.FullName, command, "local");
                var failed = await Run("serve", "--urls=http://127.0.0.1:0").ConfigureAwait(true);
                Assert.NotEqual(0, failed.Exit);
                Assert.Contains("The table framework.cache_entries is missing.", failed.Output + failed.Error, StringComparison.Ordinal);
                var publish = await Run("migrations:publish").ConfigureAwait(true);
                Assert.True(publish.Exit == 0, publish.Error);
                Assert.Contains("_cache.sql", publish.Output, StringComparison.Ordinal);
                var again = await Run("migrations:publish").ConfigureAwait(true);
                Assert.True(again.Exit == 0, again.Error);
                Assert.DoesNotContain("Created ", again.Output, StringComparison.Ordinal);
                var migrate = await Run("migrate").ConfigureAwait(true);
                Assert.True(migrate.Exit == 0, migrate.Error);
                var central = new CentralPostgres(database);
                await using var lifetime = central.ConfigureAwait(true);
                var cache = new Larasharp.Framework.Cache.Drivers.DatabaseCache(central.Files);
                await cache.InitializeAsync(Token).ConfigureAwait(true);
            }
            finally
            {
                workspace.Delete(true);
            }
        }, Token);

    private static async Task<(int Exit, string Output, string Error)> RunAsync(string database, string[] args)
    {
        var workspace = RuntimeProcess.CreateWorkspace("cache startup ");
        try
        {
            Configure(workspace, database);
            return await RuntimeProcess.ExecuteStreamsAsync(workspace.FullName, args, "local").ConfigureAwait(true);
        }
        finally
        {
            workspace.Delete(true);
        }
    }

    private static void Configure(DirectoryInfo workspace, string database)
    {
        var config = new NpgsqlConnectionStringBuilder(database);
        TestEnvFile.Write(workspace.FullName, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["CACHE_STORE"] = "database",
            ["DB_HOST"] = config.Host!,
            ["DB_PORT"] = config.Port.ToString(CultureInfo.InvariantCulture),
            ["DB_DATABASE"] = config.Database!,
            ["DB_USERNAME"] = config.Username!,
            ["DB_PASSWORD"] = config.Password!,
            ["MAINTENANCE_DRIVER"] = "cache",
        });
    }
}
