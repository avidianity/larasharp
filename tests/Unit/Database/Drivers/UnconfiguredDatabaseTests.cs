using Larasharp.App.Bootstrap;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Console;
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
            var (exit, error) = await RunAsync(database, static settings => settings, arguments);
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
            settings => settings with { Password = new Secret(password), CommandTimeoutSeconds = 7200 },
            "migrate");
        Assert.Equal((1, expected), (exit, error));
    }

    /// <summary>These applications cannot start without a database, so not even a command that needs no connection runs.</summary>
    [Theory]
    [InlineData("CACHE_STORE=database\n" + Postgres, Missing)]
    [InlineData("QUEUE_CONNECTION=database\n" + Postgres + "DB_PASSWORD=change-me\n", Example)]
    [InlineData("DB_CONNECTION=sqlite\nDB_DATABASE=\n", "DB_DATABASE is required.")]
    [InlineData("DB_CONNECTION=sqlite\nDB_DATABASE='  '\n", "DB_DATABASE is required.")]
    [InlineData("DB_CONNECTION=sqlite\n", "DB_DATABASE is required.")]
    public async Task PublishAndMigrateNameTheSetting(string environment, string expected)
    {
        foreach (var command in (string[])["migrations:publish", "migrate"])
            Assert.Equal((1, expected), await RunAsync(environment, static settings => settings, command));
    }

    [Fact]
    public async Task PublishRunsWithoutAPassword() =>
        Assert.Equal((0, ""), await RunAsync(Postgres, static settings => settings, "migrations:publish"));

    [Fact]
    public async Task CodeCanClearTheSqliteDatabase()
    {
        var (exit, error) = await RunAsync(
            "DB_CONNECTION=sqlite\nDB_DATABASE=app.sqlite\n", static settings => settings with { Database = "", BusyTimeoutMilliseconds = 4_000_000 }, "migrate");
        Assert.Equal((1, "DB_DATABASE is required."), (exit, error));
    }

    private static async Task<(int Exit, string Error)> RunAsync(string database, Func<DatabaseOptions, DatabaseOptions> change, params string[] arguments)
    {
        using var workspace = new TempWorkspace();
        var example = await File.ReadAllLinesAsync(
            Path.Combine(ProjectRoot.Find(AppContext.BaseDirectory), ".env.example"), TestContext.Current.CancellationToken).ConfigureAwait(false);
        workspace.WriteOwnerOnly(".env",
            string.Join('\n', example.Where(static line => !line.StartsWith("DB_", StringComparison.Ordinal))) + "\n" + database);
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exit = await ApplicationDefinition.Create(typeof(Application).Assembly)
            .WithConfig((config, _) => config.Database = change(config.Database))
            .CreateConsole(workspace.Root).RunAsync(arguments, output, error).ConfigureAwait(false);
        return (exit, error.ToString().Trim());
    }
}
