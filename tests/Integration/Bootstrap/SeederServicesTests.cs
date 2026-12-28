using Larasharp.App.Bootstrap;
using Larasharp.Framework.Bootstrap;
using Larasharp.Tests.Integration.Database;
using Larasharp.Tests.Support.Bootstrap;
using Larasharp.Tests.Support.Core;
using Larasharp.Tests.Support.Database;
using Larasharp.Framework.Console;
using Npgsql;
using System.Globalization;
using Xunit;

namespace Larasharp.Tests.Integration.Bootstrap;

[Trait("Category", "Integration")]
public sealed class SeederServicesTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact(SkipUnless = nameof(DatabaseTests.Configured), SkipType = typeof(DatabaseTests), Skip = "Requires PostgreSQL")]
    public Task ASeederUsesTheDatabaseTheCacheAndTheQueue() =>
        TemplateDatabase.RunAsync(Environment.GetEnvironmentVariable("TEST_DATABASE_URL")!, SeedAsync, Token);

    private static async Task SeedAsync(string connectionString)
    {
        using var workspace = new TempWorkspace();
        var database = new NpgsqlConnectionStringBuilder(connectionString);
        File.Copy(Path.Combine(ProjectRoot.Find(AppContext.BaseDirectory), ".env.example"), workspace.PathOf(".env.example"));
        TestEnvFile.Write(workspace.Root, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["DB_HOST"] = database.Host!,
            ["DB_PORT"] = database.Port.ToString(CultureInfo.InvariantCulture),
            ["DB_DATABASE"] = database.Database!,
            ["DB_USERNAME"] = database.Username!,
            ["DB_PASSWORD"] = database.Password!,
            ["QUEUE_CONNECTION"] = "database",
        });
        var source = NpgsqlDataSource.Create(connectionString);
        await using var lifetime = source.ConfigureAwait(true);
        await ScalarAsync(source, "create table seeded_orders (reference text not null)").ConfigureAwait(true);

        using var error = new StringWriter(CultureInfo.InvariantCulture);
        var exit = await ApplicationDefinition.Create(typeof(Application).Assembly).WithPackages(Packages.All)
            .WithProviders(static () => [new SeederTypes()])
            .CreateConsole(workspace.Root)
            .RunAsync(["db:seed", "--class=ServiceSeeder"], TextWriter.Null, error).ConfigureAwait(true);

        Assert.Equal("", error.ToString());
        Assert.Equal(0, exit);
        Assert.Equal(ServiceSeeder.Reference, await ScalarAsync(source, "select reference from seeded_orders").ConfigureAwait(true));
        Assert.Contains(ServiceSeeder.Reference, (string)(await ScalarAsync(source, "select payload::text from framework.jobs").ConfigureAwait(true))!, StringComparison.Ordinal);
    }

    private static async Task<object?> ScalarAsync(NpgsqlDataSource source, string sql)
    {
        var command = source.CreateCommand(sql);
        await using var lifetime = command.ConfigureAwait(true);
        return await command.ExecuteScalarAsync(Token).ConfigureAwait(true);
    }
}
