using Larasharp.App.Bootstrap;
using Larasharp.Framework.Console;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Tests.Support.Core;
using Larasharp.Tests.Support.Database;
using Npgsql;
using Xunit;

namespace Larasharp.Tests.Integration.Database;

/// <summary>A database command changes nothing while the settings are the ones of the example file, even when a server accepts them.</summary>
public sealed class UnconfiguredDatabaseTests
{
    private const string ExamplePassword = "change-me";

    private static CancellationToken Token => TestContext.Current.CancellationToken;
    private static string? Admin => Environment.GetEnvironmentVariable("TEST_DATABASE_URL");
    public static bool Configured => !string.IsNullOrEmpty(Admin);

    [Trait("Category", "Integration")]
    [Theory(SkipUnless = nameof(Configured), Skip = "Set TEST_DATABASE_URL to a disposable PostgreSQL server.")]
    [InlineData("migrate", "--no-history-check")]
    [InlineData("db:wipe", "--force")]
    public async Task ThePasswordOfTheExampleFileChangesNothing(params string[] arguments)
    {
        var name = $"example_{Guid.NewGuid():N}";
        await TemplateDatabase.ExecuteAsync(Admin!, $"create role {name} login password '{ExamplePassword}'").ConfigureAwait(true);
        try
        {
            await TemplateDatabase.ExecuteAsync(Admin!, $"create database {name} owner {name}").ConfigureAwait(true);
            var settings = new NpgsqlConnectionStringBuilder(Admin!) { Database = name, Username = name, Password = ExamplePassword, Pooling = false };
            await TemplateDatabase.ExecuteAsync(settings.ConnectionString, "create table kept (id int)").ConfigureAwait(true);

            var (exit, error) = await RunAsync(settings, arguments).ConfigureAwait(true);

            Assert.Equal(["kept"], await ReadTablesAsync(settings.ConnectionString).ConfigureAwait(true));
            Assert.Equal((1, "DB_PASSWORD still has the value of the example file."), (exit, error));
        }
        finally
        {
            await TemplateDatabase.ExecuteAsync(Admin!, $"drop database if exists {name} with (force)").ConfigureAwait(true);
            await TemplateDatabase.ExecuteAsync(Admin!, $"drop role {name}").ConfigureAwait(true);
        }
    }

    private static async Task<(int Exit, string Error)> RunAsync(NpgsqlConnectionStringBuilder settings, string[] arguments)
    {
        using var workspace = new TempWorkspace();
        var example = await File.ReadAllTextAsync(Path.Combine(ProjectRoot.Find(AppContext.BaseDirectory), ".env.example"), Token).ConfigureAwait(false);
        workspace.WriteOwnerOnly(".env",
            $"{example}\nDB_HOST={settings.Host}\nDB_PORT={settings.Port}\nDB_DATABASE={settings.Database}\nDB_USERNAME={settings.Username}\n");
        var migrations = Path.Combine(workspace.Root, "database", "migrations", "pgsql");
        Directory.CreateDirectory(migrations);
        await File.WriteAllTextAsync(Path.Combine(migrations, "20260101000000_items.sql"), "create table items (id int);\n", Token).ConfigureAwait(false);
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exit = await Application.Configure().CreateConsole(workspace.Root).RunAsync(arguments, output, error).ConfigureAwait(false);
        return (exit, error.ToString().Trim());
    }

    private static async Task<IReadOnlyList<string>> ReadTablesAsync(string database)
    {
        var driver = new PostgresDatabaseDriver();
        var connection = new DatabaseConnection("kept", driver, driver.CreateDataSource(PostgresConnectionOptions.FromConnectionString("kept", database)));
        await using var lifetime = connection.ConfigureAwait(false);
        return await connection.QueryAsync(driver.ListTables, static row => row.GetString(1), Token).ConfigureAwait(false);
    }
}
