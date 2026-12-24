using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Tests.Support.Core;
using Xunit;

namespace Larasharp.Tests.Unit.Database;

/// <summary>Checks that a seed command without a usable default names the seeders that exist.</summary>
public sealed class SeederChoiceTests
{
    [Theory]
    [InlineData("db:seed", "There is no seeder 'DatabaseSeeder' and no SQL file 'seed.sql'. Choose a seeder with --class: OrderSeeder, UserSeeder.", "UserSeeder", "OrderSeeder")]
    [InlineData("db:seed", "There is no seeder 'DatabaseSeeder' and no SQL file 'seed.sql'.")]
    [InlineData("db:seed --class=Nope", "Seeder 'Nope' is not registered. Choose a seeder with --class: OrderSeeder, UserSeeder.", "UserSeeder", "OrderSeeder")]
    [InlineData("db:seed --class=Nope", "Seeder 'Nope' is not registered.")]
    public async Task ErrorNamesTheSeedersThatExist(string command, string expected, params string[] names)
    {
        using var workspace = new TempWorkspace();
        var token = TestContext.Current.CancellationToken;
        var (folder, _, options, driver) = await SqliteTestFixture.InitAndMigrateAsync(
            workspace, "app.sqlite", "-- +migrate Up\ncreate table items (id integer);\n", token);

        var error = await Assert.ThrowsAnyAsync<Exception>(() => MigrationCommand.RunAsync(
            command.Split(' '), options, driver, "local", folder, MigrationOptions.Default,
            names.ToDictionary(static name => name, static ISeeder (_) => new EmptySeeder(), StringComparer.Ordinal), token));

        Assert.Equal(expected, error.Message);
    }

    private sealed class EmptySeeder : ISeeder
    {
        public Task SeedAsync(IDatabaseConnection connection, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
