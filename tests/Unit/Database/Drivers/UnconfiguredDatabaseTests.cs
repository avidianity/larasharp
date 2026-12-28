using Larasharp.App.Bootstrap;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Console;
using Larasharp.Framework.Database;
using Larasharp.Framework.Support;
using Larasharp.Tests.Support.Core;
using Xunit;

namespace Larasharp.Tests.Unit.Database.Drivers;

/// <summary>Without a configured database, a database command names the setting to change.</summary>
public sealed class UnconfiguredDatabaseTests
{
    private const string Example = "DB_PASSWORD still has the value of the example file.";
    private const string Missing = "DB_PASSWORD is required.";
    // No server listens on this port, so that a wrong attempt to connect reaches nothing.
    private const string Postgres = "DB_HOST=127.0.0.1\nDB_PORT=1\nDB_DATABASE=app\nDB_USERNAME=app\n";

    [Theory]
    [InlineData(Postgres + "DB_PASSWORD=change-me\n", Example)]
    [InlineData(Postgres + "DB_PASSWORD=\n", Missing)]
    [InlineData(Postgres, Missing)]
    [InlineData("", Missing)]
    public async Task CommandsNameTheSetting(string database, string expected)
    {
        foreach (var arguments in (string[][])[["migrate"], ["db:wipe", "--force"]])
        {
            var (exit, error) = await RunAsync(database, static _ => { }, arguments);
            Assert.Equal((1, expected), (exit, error));
        }
    }

    [Theory]
    [InlineData("change-me", Example)]
    [InlineData("", Missing)]
    public async Task APasswordThatCodeSetsHasTheSameRule(string password, string expected)
    {
        var (exit, error) = await RunAsync(
            Postgres + "DB_PASSWORD=secret\n",
            store => store.Change<PostgresSettings>((settings, _) => settings with { Password = new Secret(password) }),
            "migrate");
        Assert.Equal((1, expected), (exit, error));
    }

    /// <summary>Migrate and startup checks fail when the database is missing or unconfigured.</summary>
    [Theory]
    [InlineData("CACHE_STORE=database\n" + Postgres, Missing)]
    [InlineData("QUEUE_CONNECTION=database\n" + Postgres + "DB_PASSWORD=change-me\n", Example)]
    [InlineData("DB_CONNECTION=sqlite\nDB_DATABASE=\n", "DB_DATABASE is required.")]
    [InlineData("DB_CONNECTION=sqlite\nDB_DATABASE='  '\n", "DB_DATABASE is required.")]
    [InlineData("DB_CONNECTION=sqlite\n", "DB_DATABASE is required.")]
    public async Task MigrateNamesTheSetting(string environment, string expected)
    {
        Assert.Equal((1, expected), await RunAsync(environment, static _ => { }, "migrate"));
    }

    [Theory]
    [InlineData(Postgres)]
    [InlineData("CACHE_STORE=database\n" + Postgres)]
    [InlineData("DB_CONNECTION=sqlite\n")]
    public async Task PublishRunsWithoutDatabaseCredentials(string environment) =>
        Assert.Equal((0, ""), await RunAsync(environment, static _ => { }, "migrations:publish"));

    [Fact]
    public async Task CodeCanClearTheSqliteDatabase()
    {
        var (exit, error) = await RunAsync(
            "DB_CONNECTION=sqlite\nDB_DATABASE=app.sqlite\n",
            static store => store.Change<SqliteSettings>((settings, _) => settings with { Database = "" }),
            "migrate");
        Assert.Equal((1, "DB_DATABASE is required."), (exit, error));
    }

    private static async Task<(int Exit, string Error)> RunAsync(string database, Action<SettingsStore> change, params string[] arguments)
    {
        using var workspace = new TempWorkspace();
        var example = await File.ReadAllLinesAsync(
            Path.Combine(ProjectRoot.Find(AppContext.BaseDirectory), ".env.example"), TestContext.Current.CancellationToken).ConfigureAwait(false);
        workspace.WriteOwnerOnly(".env",
            string.Join('\n', example.Where(static line => !line.StartsWith("DB_", StringComparison.Ordinal))) + "\n" + database);
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exit = await ApplicationDefinition.Create(typeof(Application).Assembly).WithPackages(Packages.All)
            .WithConfig(config => change(config))
            .CreateConsole(workspace.Root).RunAsync(arguments, output, error).ConfigureAwait(false);
        return (exit, error.ToString().Trim());
    }
}
