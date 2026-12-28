using Larasharp.Tests.Integration.Releases;
using Larasharp.Tests.Integration.Tenancy;
using Larasharp.Framework.Cache.Drivers;
using Microsoft.Extensions.Diagnostics.HealthChecks;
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
        Assert.Contains("28P01", result.Log, StringComparison.Ordinal);
        Assert.Contains("PostgresException", result.Log, StringComparison.Ordinal);
        Assert.DoesNotContain("PostgresException", output, StringComparison.Ordinal);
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
                var cache = new DatabaseCache(central.Files);
                await cache.InitializeAsync(Token).ConfigureAwait(true);
            }
            finally
            {
                workspace.Delete(true);
            }
        }, Token);

    [Theory(Skip = "Requires disposable service", SkipUnless = nameof(CacheTests.DatabaseEnabled), SkipType = typeof(CacheTests))]
    [InlineData("cache:clear")]
    [InlineData("cache:prune")]
    [InlineData("down")]
    [InlineData("up")]
    public Task MissingTablesNameTheMigrationCommands(string command) => TemplateDatabase.RunFreshAsync(
        Environment.GetEnvironmentVariable("DRIVER_POSTGRES")!, async database =>
        {
            var result = await RunAsync(database, [command]).ConfigureAwait(true);
            Assert.NotEqual(0, result.Exit);
            Assert.Contains("The table framework.cache_entries is missing. Run 'dotnet run --project app -- migrations:publish' and 'dotnet run --project app -- migrate'.",
                result.Output + result.Error, StringComparison.Ordinal);
        }, Token);

    [Theory(Skip = "Requires disposable service", SkipUnless = nameof(CacheTests.DatabaseEnabled), SkipType = typeof(CacheTests))]
    [InlineData(false, "permission denied for schema framework")]
    [InlineData(true, "framework.cache_entries")]
    public Task ServeReportsDeniedAccess(bool usage, string expected) => TemplateDatabase.RunAsync(
        Environment.GetEnvironmentVariable("DRIVER_POSTGRES")!, async database =>
        {
            var central = new CentralPostgres(database);
            await using var lifetime = central.ConfigureAwait(true);
            var role = "cache_" + Guid.NewGuid().ToString("N");
            var login = new NpgsqlConnectionStringBuilder(database) { Username = role, Password = Guid.NewGuid().ToString("N") };
            async Task Execute(string sql)
            {
                using var command = central.Source.CreateCommand(sql);
                await command.ExecuteNonQueryAsync(Token).ConfigureAwait(true);
            }
            await Execute($"create role {role} login password '{login.Password}'").ConfigureAwait(true);
            try
            {
                if (usage)
                {
                    await Execute($"grant usage on schema framework to {role}").ConfigureAwait(true);
                    var limited = new CentralPostgres(login.ConnectionString);
                    await using var limitedLifetime = limited.ConfigureAwait(true);
                    var cache = new DatabaseCache(limited.Files);
                    var health = await cache.CheckHealthAsync(new HealthCheckContext(), Token).ConfigureAwait(true);
                    Assert.Equal(HealthStatus.Unhealthy, health.Status);
                    Assert.Contains(expected, health.Description, StringComparison.Ordinal);
                    await Execute($"grant select, insert, update, delete on framework.cache_entries to {role}").ConfigureAwait(true);
                    health = await cache.CheckHealthAsync(new HealthCheckContext(), Token).ConfigureAwait(true);
                    Assert.Contains("framework.cache_locks", health.Description, StringComparison.Ordinal);
                    await Execute($"revoke all on framework.cache_entries from {role}").ConfigureAwait(true);
                }
                var result = await RunAsync(login.ConnectionString, ["serve", "--urls=http://127.0.0.1:0"]).ConfigureAwait(true);
                var output = result.Output + result.Error;
                Assert.NotEqual(0, result.Exit);
                if (usage)
                    Assert.Contains(expected, output, StringComparison.Ordinal);
                else
                {
                    Assert.Contains(expected, result.Log, StringComparison.Ordinal);
                    Assert.DoesNotContain(expected, output, StringComparison.Ordinal);
                }
                Assert.DoesNotContain("   at ", output, StringComparison.Ordinal);
                Assert.DoesNotContain(login.Password!, output, StringComparison.Ordinal);
                Assert.DoesNotContain("dbug:", output, StringComparison.Ordinal);
            }
            finally
            {
                await Execute($"drop owned by {role}; drop role {role}").ConfigureAwait(true);
            }
        }, Token);

    [UnixDatabaseFact]
    public Task WarningLevelOmitsDebugMessagesOnShutdown() => TenancyDrivers.RunAsync("pgsql", async app =>
    {
        var server = ReleaseProcess.Start(app, "test", "serve", "--urls=http://127.0.0.1:0");
        await using var lifetime = server.ConfigureAwait(false);
        await server.WaitUntilAsync(() => Task.FromResult(server.Output.Contains("Now listening on:", StringComparison.Ordinal))).ConfigureAwait(false);
        server.Terminate();
        await server.ExitsAsync().ConfigureAwait(false);
        Assert.DoesNotContain("dbug:", server.Output, StringComparison.Ordinal);
    }, "LOG_LEVEL=warning\n");

    [Fact]
    public async Task SqliteSharesMaintenanceAcrossProcessesWithPrivateFiles()
    {
        var workspace = RuntimeProcess.CreateWorkspace("cache permissions ");
        try
        {
            var path = Path.Combine(workspace.FullName, "app.sqlite");
            File.WriteAllBytes(path, []);
            var mode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(path, mode);
            TestEnvFile.Write(workspace.FullName, new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["DB_CONNECTION"] = "sqlite",
                ["DB_DATABASE"] = path,
                ["CACHE_STORE"] = "database",
                ["MAINTENANCE_DRIVER"] = "cache",
            });
            Task<(int Exit, string Output, string Error)> Run(params string[] command) =>
                RuntimeProcess.ExecuteStreamsAsync(workspace.FullName, command, "local");
            var down = await Run("down");
            Assert.True(down.Exit == 0, down.Error);
            var about = await Run("about", "--only=environment");
            Assert.Contains("maintenance: down", about.Output, StringComparison.Ordinal);
            var up = await Run("up");
            Assert.True(up.Exit == 0, up.Error);
            if (!OperatingSystem.IsWindows())
                Assert.Equal(mode, File.GetUnixFileMode(Path.ChangeExtension(path, "cache.sqlite")));
        }
        finally
        {
            workspace.Delete(true);
        }
    }

    private static async Task<(int Exit, string Output, string Error, string Log)> RunAsync(string database, string[] args)
    {
        var workspace = RuntimeProcess.CreateWorkspace("cache startup ");
        try
        {
            Configure(workspace, database);
            var result = await RuntimeProcess.ExecuteStreamsAsync(workspace.FullName, args, "local").ConfigureAwait(true);
            var path = Path.Combine(workspace.FullName, "storage", "logs", "larasharp.log");
            var log = File.Exists(path) ? await File.ReadAllTextAsync(path, Token).ConfigureAwait(true) : string.Empty;
            return (result.Exit, result.Output, result.Error, log);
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
            ["LOG_LEVEL"] = "warning",
            ["LOG_CHANNEL"] = "single",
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
