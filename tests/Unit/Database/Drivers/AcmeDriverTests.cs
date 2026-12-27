using Larasharp.App.Bootstrap;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Foundation.Contracts;
using Larasharp.Tests.Support.Core;
using Larasharp.Tests.Support.Database;
using Xunit;

namespace Larasharp.Tests.Unit.Database.Drivers;

/// <summary>A driver of a third party works in every place that asks the driver, and no command has to start the application for it.</summary>
public sealed class AcmeDriverTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task CommandsAndDriverMembersWorkWithADriverOfAThirdParty()
    {
        using var workspace = new TempWorkspace();
        var database = Path.Combine(workspace.Root, "database", "acme.db");
        WriteSettings(workspace, $"ACME_FILE={database}\n");
        var migrations = Path.Combine(workspace.Root, "database", "migrations", "acme");

        var (exit, output, error) = await RunAsync(workspace, [], "make:migration", "items", "--down");
        Assert.True(exit == 0, error);
        var file = output.Trim();
        await File.WriteAllTextAsync(
            Path.Combine(migrations, file),
            "CREATE TABLE items (id INTEGER PRIMARY KEY, name TEXT);\nINSERT INTO items (name) VALUES ('first');\n-- +migrate Down\nDROP TABLE items;\n",
            Token);

        (exit, output, error) = await RunAsync(workspace, [], "migrate");
        Assert.True(exit == 0, error);
        Assert.Contains(file, output, StringComparison.Ordinal);
        Assert.True(File.Exists(database));
        await using var services = Build(workspace);
        var manager = services.GetRequiredService<IDatabaseManager>();
        await AssertDriverMembersAsync(manager);

        (exit, _, error) = await RunAsync(workspace, [], "migrate:rollback");
        Assert.True(exit == 0, error);
        Assert.DoesNotContain("items", await ReadTablesAsync(manager.CentralConnection()));
    }

    [Fact]
    public async Task MigrateNamesTheMissingSettingOfTheDriver()
    {
        using var workspace = new TempWorkspace();
        WriteSettings(workspace, "");
        var (exit, _, error) = await RunAsync(workspace, [], "migrate");
        Assert.Equal((1, "ACME_FILE is required."), (exit, error.Trim()));
    }

    [Theory]
    [InlineData("pgsql", "DB_CONNECTION=pgsql needs the package Larasharp.Database.Postgres.")]
    [InlineData("sqlite", "DB_CONNECTION=sqlite needs the package Larasharp.Database.Sqlite.")]
    [InlineData("other", "DB_CONNECTION=other names a driver that no installed package registers.")]
    public async Task MissingDriverNamesItsPackage(string driver, string expected)
    {
        using var workspace = new TempWorkspace();
        SqliteTestFixture.WriteSqliteEnv(workspace, "AcmeApp", driver, "database/app.sqlite");
        await File.AppendAllTextAsync(Path.Combine(workspace.Root, ".env"), "DB_HOST=127.0.0.1\nDB_PORT=5432\nDB_USERNAME=app\nDB_PASSWORD=secret\n", Token);
        await using var services = Build(workspace);
        var error = Assert.Throws<InvalidDataException>(services.GetRequiredService<IDatabaseManager>);
        Assert.Equal(expected, error.Message);
    }

    [Fact]
    public async Task MakeMigrationFindsTheDriverWhenOtherSettingsAreWrong()
    {
        using var workspace = new TempWorkspace();
        workspace.WriteOwnerOnly(".env", "APP_ENV=not_valid\nDB_CONNECTION=Acme\n");
        var (exit, output, error) = await RunAsync(workspace, [new NeedsSettings()], "make:migration", "items");
        Assert.True(exit == 0, error);
        Assert.True(File.Exists(Path.Combine(workspace.Root, "database", "migrations", "acme", output.Trim())));
    }

    [Fact]
    public async Task MakeMigrationNamesEveryInstalledDriverForAnUnknownOne()
    {
        using var workspace = new TempWorkspace();
        workspace.WriteOwnerOnly(".env", "DB_CONNECTION=mysql\n");
        var (exit, _, error) = await RunAsync(workspace, [new NeedsSettings()], "make:migration", "items");
        Assert.Equal(1, exit);
        Assert.Equal("Database driver 'mysql' is not registered. Set DB_CONNECTION to one of: acme, pgsql, sqlite.", error.Trim());
        Assert.False(Directory.Exists(Path.Combine(workspace.Root, "database")));
    }

    private static async Task AssertDriverMembersAsync(IDatabaseManager manager)
    {
        var connection = manager.CentralConnection();
        var driver = Assert.IsType<AcmeDatabaseDriver>(connection.Driver);
        Assert.Equal("acme", manager.CentralOptions.Driver);
        Assert.Equal(StoreReach.Machine, driver.ReachOf(manager.CentralOptions));
        Assert.Contains("items", await ReadTablesAsync(connection).ConfigureAwait(false));
        Assert.True(await driver.ExistsAsync(connection, new DatabaseLookup("items", "name", "first", []), Token).ConfigureAwait(false));
        Assert.False(await driver.ExistsAsync(connection, new DatabaseLookup("items", "name", "second", []), Token).ConfigureAwait(false));
        var names = await connection.QueryAsync(driver.ReadAsText("main", "items"), static row => row.GetString(1), Token).ConfigureAwait(false);
        Assert.Equal(["first"], names);
    }

    private static async Task<IReadOnlyList<string>> ReadTablesAsync(IDatabaseConnection connection) =>
        await connection.QueryAsync(connection.Driver.ListTables, static row => row.GetString(1), Token).ConfigureAwait(false);

    private static ServiceProvider Build(TempWorkspace workspace)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        new AcmeDatabaseServiceProvider().Register(services);
        new DatabaseServiceProvider(ApplicationOptions.Load(Path.Combine(workspace.Root, ".env"))).Register(services);
        return services.BuildServiceProvider();
    }

    private static void WriteSettings(TempWorkspace workspace, string settings)
    {
        SqliteTestFixture.WriteSqliteEnv(workspace, "AcmeApp", "acme", "not-used");
        File.AppendAllText(Path.Combine(workspace.Root, ".env"), settings);
    }

    private static async Task<(int Exit, string Output, string Error)> RunAsync(
        TempWorkspace workspace, IServiceProviderModule[] application, params string[] arguments)
    {
        var definition = ApplicationDefinition.Create(typeof(Application).Assembly)
            .WithPackages(static () => [new AcmeDatabaseServiceProvider()])
            .WithProviders(() => application);
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exit = await definition.CreateConsole(workspace.Root).RunAsync(arguments, output, error).ConfigureAwait(false);
        return (exit, output.ToString(), error.ToString());
    }

    private sealed class NeedsSettings : IServiceProviderModule
    {
        public void Register(IServiceCollection services) => throw new InvalidDataException("SAMPLE_KEY is required.");
    }
}
