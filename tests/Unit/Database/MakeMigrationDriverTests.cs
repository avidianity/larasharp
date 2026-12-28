using Larasharp.App.Bootstrap;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Database;
using Larasharp.Framework.OAuth;
using Larasharp.Tests.Support.Core;
using Xunit;

namespace Larasharp.Tests.Unit.Database;

public sealed class MakeMigrationDriverTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task MakeMigrationUsesLoadedConfigurationDriverWhenDbConnectionIsUnset()
    {
        using var workspace = new TempWorkspace();
        workspace.WriteOwnerOnly(".env", string.Join('\n',
            "APP_NAME=SqliteDefaultApp",
            "APP_ENV=local",
            "DB_HOST=127.0.0.1",
            "DB_PORT=5432",
            "DB_DATABASE=database/app.sqlite",
            "DB_USERNAME=app",
            "DB_PASSWORD=secret",
            "CACHE_STORE=array",
            "QUEUE_CONNECTION=sync",
            "FILESYSTEM_DISK=local",
            "FILESYSTEM_URL=https://localhost/files/",
            "FILESYSTEM_KEY=" + new string('a', 64),
            "LOG_CHANNEL=null",
            "LOG_STACK=daily",
            "LOG_LEVEL=info",
            "LOG_DAILY_DAYS=14",
            "MAIL_MAILER=log",
            "RATE_LIMIT_PER_MINUTE=60",
            "OTEL_ENABLED=false",
            "OTEL_EXPORTER_OTLP_ENDPOINT=http://localhost:4317") + "\n");

        var definition = ApplicationDefinition.Create(typeof(ApplicationDefinition).Assembly).WithPackages(Packages.All)
            .WithConfig(config =>
                config.Change<DatabaseOptions>((database, env) => database with { Driver = env.String("DB_CONNECTION", "sqlite") }));
        Assert.Equal("sqlite", definition.LoadConfiguration(workspace.Root).Get<DatabaseOptions>().Driver);
        var kernel = definition.CreateConsole(workspace.Root);
        using var output = new StringWriter();
        using var error = new StringWriter();

        Assert.Equal(0, await kernel.RunAsync(["make:migration", "from_config_default"], output, error));
        Assert.Empty(error.ToString());
        Assert.True(File.Exists(Path.Combine(workspace.Root, "database", "migrations", "sqlite", output.ToString().Trim())));
    }

    /// <summary>The console hides the text of the system, so the error must name the folder itself.</summary>
    [Theory]
    [InlineData("make:migration", "orders")]
    [InlineData("migrations:publish")]
    public async Task ARefusedWriteNamesTheFolder(params string[] arguments)
    {
        using var fixture = new Fixture();
        Directory.CreateDirectory(Path.Combine(fixture.Root, "database"));
        await File.WriteAllTextAsync(Path.Combine(fixture.Root, "database", "migrations"), "", Token);
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exit = await ApplicationDefinition.Create(typeof(Application).Assembly).WithPackages(static () => [.. Packages.All(), new OAuthServiceProvider()])
            .CreateConsole(fixture.Root).RunAsync(arguments, output, error);
        Assert.Equal(1, exit);
        Assert.Equal($"Cannot write to '{Path.Combine(fixture.Root, "database", "migrations", "pgsql")}'. Check the rights and the free space.", error.ToString().Trim());
    }

    [Fact]
    public async Task MakeMigrationFallsBackToEnvironmentWhenConfigurationCannotLoadAndRejectsInvalidDriver()
    {
        // 1. .env has DB_HOST (incomplete config -> fallback), both folders exist -> pgsql
        using (var ws = new TempWorkspace())
        {
            ws.WriteOwnerOnly(".env", "DB_HOST=localhost\n");
            Directory.CreateDirectory(Path.Combine(ws.Root, "database", "migrations", "pgsql"));
            Directory.CreateDirectory(Path.Combine(ws.Root, "database", "migrations", "sqlite"));
            var (exit, output, error) = await RunMakeMigrationAsync(ws.Root, "env_host_both");
            Assert.Equal(0, exit);
            Assert.Empty(error);
            Assert.True(File.Exists(Path.Combine(ws.Root, "database", "migrations", "pgsql", output.Trim())));
        }

        // 2. .env has DB_HOST, only sqlite/ exists -> no folder inference -> pgsql
        using (var ws = new TempWorkspace())
        {
            ws.WriteOwnerOnly(".env", "DB_HOST=localhost\n");
            Directory.CreateDirectory(Path.Combine(ws.Root, "database", "migrations", "sqlite"));
            var (exit, output, error) = await RunMakeMigrationAsync(ws.Root, "env_host_sqlite_dir");
            Assert.Equal(0, exit);
            Assert.Empty(error);
            Assert.True(File.Exists(Path.Combine(ws.Root, "database", "migrations", "pgsql", output.Trim())));
        }

        // 3. .env has DB_HOST, .env.example says sqlite -> .env wins -> pgsql
        using (var ws = new TempWorkspace())
        {
            ws.WriteOwnerOnly(".env", "DB_HOST=localhost\n");
            await File.WriteAllTextAsync(Path.Combine(ws.Root, ".env.example"), "DB_CONNECTION=sqlite\n", Token);
            var (exit, output, error) = await RunMakeMigrationAsync(ws.Root, "env_host_example_sqlite");
            Assert.Equal(0, exit);
            Assert.Empty(error);
            Assert.True(File.Exists(Path.Combine(ws.Root, "database", "migrations", "pgsql", output.Trim())));
        }

        // 4. APP_ENV=local, .env.local has DB_HOST, .env says sqlite -> .env.local wins -> pgsql
        using (var ws = new TempWorkspace())
        {
            ws.WriteOwnerOnly(".env", "DB_CONNECTION=sqlite\n");
            ws.WriteOwnerOnly(".env.local", "DB_HOST=localhost\n");
            await AssertMakeMigrationWithEnvAsync(ws.Root, "env_local_wins", "APP_ENV", "local", "pgsql");
        }

        // 5. APP_NAME in process env -> .env.example (sqlite) is not read -> pgsql
        using (var ws = new TempWorkspace())
        {
            await File.WriteAllTextAsync(Path.Combine(ws.Root, ".env.example"), "DB_CONNECTION=sqlite\n", Token);
            await AssertMakeMigrationWithEnvAsync(ws.Root, "env_wins", "APP_NAME", "FromEnv", "pgsql");
        }

        // 6. DB_CONNECTION=a/b gives a clear error and does not create any folder.
        using (var ws = new TempWorkspace())
        {
            ws.WriteOwnerOnly(".env", "DB_CONNECTION=a/b\n");
            var (exit, _, error) = await RunMakeMigrationAsync(ws.Root, "bad_slash");
            Assert.Equal(1, exit);
            Assert.Contains("DB_CONNECTION names a driver that no installed package registers.", error, StringComparison.Ordinal);
            Assert.DoesNotContain("a/b", error, StringComparison.Ordinal);
            Assert.False(Directory.Exists(Path.Combine(ws.Root, "database", "migrations", "a")));
        }
    }

    [Fact]
    public async Task StockApplicationNormalizesMixedCaseDbConnectionForConfigMigrateAndMakeMigration()
    {
        using var workspace = new TempWorkspace();
        var migrationsDir = Path.Combine(workspace.Root, "database", "migrations", "sqlite");
        Directory.CreateDirectory(migrationsDir);
        await File.WriteAllTextAsync(
            Path.Combine(migrationsDir, "20260101000000_items.sql"),
            "CREATE TABLE items (id INTEGER PRIMARY KEY);",
            Token);

        SqliteTestFixture.WriteSqliteEnv(workspace, "CaseApp", "SQLITE", "database/app.sqlite");

        var definition = Application.Configure();
        var options = definition.LoadConfiguration(workspace.Root);
        Assert.Equal("sqlite", options.Get<DatabaseOptions>().Driver);

        var kernel = definition.CreateConsole(workspace.Root);
        using var migrateOut = new StringWriter();
        using var migrateErr = new StringWriter();
        Assert.Equal(0, await kernel.RunAsync(["migrate"], migrateOut, migrateErr));
        Assert.Empty(migrateErr.ToString());
        Assert.Contains("20260101000000_items.sql 1", migrateOut.ToString(), StringComparison.Ordinal);

        using var makeOut = new StringWriter();
        using var makeErr = new StringWriter();
        Assert.Equal(0, await kernel.RunAsync(["make:migration", "add_notes"], makeOut, makeErr));
        Assert.Empty(makeErr.ToString());
        Assert.True(File.Exists(Path.Combine(migrationsDir, makeOut.ToString().Trim())));
    }

    private static async Task AssertMakeMigrationWithEnvAsync(string root, string name, string key, string value, string expectedDriver)
    {
        var previous = Environment.GetEnvironmentVariable(key);
        try
        {
            Environment.SetEnvironmentVariable(key, value);
            var (exit, output, error) = await RunMakeMigrationAsync(root, name).ConfigureAwait(false);
            Assert.Equal(0, exit);
            Assert.Empty(error);
            Assert.True(File.Exists(Path.Combine(root, "database", "migrations", expectedDriver, output.Trim())));
        }
        finally
        {
            Environment.SetEnvironmentVariable(key, previous);
        }
    }

    private static async Task<(int Exit, string Output, string Error)> RunMakeMigrationAsync(string root, string name)
    {
        var kernel = Application.Configure().CreateConsole(root);
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exit = await kernel.RunAsync(["make:migration", name], output, error).ConfigureAwait(false);
        return (exit, output.ToString(), error.ToString());
    }
}
