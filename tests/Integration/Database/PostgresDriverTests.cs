using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Testing;
using Larasharp.Tests.Support.Database;
using Npgsql;
using Xunit;

namespace Larasharp.Tests.Integration.Database;

public sealed class PostgresDriverTests
{
    private static readonly PostgresDatabaseDriver Driver = new();

    private static string? Admin => Environment.GetEnvironmentVariable("TEST_DATABASE_URL");
    public static bool Configured => !string.IsNullOrEmpty(Admin);
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Trait("Category", "Integration")]
    [Fact(SkipUnless = nameof(Configured), Skip = "Set TEST_DATABASE_URL to a disposable PostgreSQL server.")]
    public async Task CreatesAMissingDatabaseOnceForManyCallers()
    {
        var central = PostgresConnectionOptions.FromConnectionString("default", new NpgsqlConnectionStringBuilder(Admin!) { Pooling = false }.ConnectionString);
        var target = new DatabaseTarget($"Driver {Guid.NewGuid():N}");
        try
        {
            var missing = await Assert.ThrowsAsync<PostgresException>(() => ReadNameAsync(central, target)).ConfigureAwait(true);
            Assert.True(Driver.IsMissingDatabase(missing, target.Database));
            Assert.False(Driver.IsMissingDatabase(missing, "Driver"));

            await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Driver.CreateIfMissingAsync(central, target, Token))).ConfigureAwait(true);
            await Driver.CreateIfMissingAsync(central, target, Token).ConfigureAwait(true);

            Assert.Equal(target.Database, await ReadNameAsync(central, target).ConfigureAwait(true));
        }
        finally
        {
            await TemplateDatabase.ExecuteAsync(Admin!, $"drop database if exists {Driver.QuoteIdentifier(target.Database)}").ConfigureAwait(true);
        }
    }

    [Fact]
    public async Task SqliteSatisfiesTheDatabaseDriverContract()
    {
        var driver = new SqliteDatabaseDriver();
        var connection = new DatabaseConnection("default", driver, driver.CreateDataSource(new SqliteConnectionOptions("default", ":memory:")));
        await using var lifetime = connection.ConfigureAwait(true);
        await DriverContracts.VerifyDatabaseDriverAsync(() => connection, Token).ConfigureAwait(true);
    }

    [Trait("Category", "Integration")]
    [Fact(SkipUnless = nameof(Configured), Skip = "Set TEST_DATABASE_URL to a disposable PostgreSQL server.")]
    public Task PostgresSatisfiesTheDatabaseDriverContract() => TemplateDatabase.RunFreshAsync(Admin!, static async database =>
    {
        var connection = new DatabaseConnection("default", Driver, Driver.CreateDataSource(PostgresConnectionOptions.FromConnectionString("default", database)));
        await using var lifetime = connection.ConfigureAwait(false);
        await DriverContracts.VerifyDatabaseDriverAsync(() => connection, Token).ConfigureAwait(false);
    }, Token);

    [Trait("Category", "Integration")]
    [Fact(SkipUnless = nameof(Configured), Skip = "Set TEST_DATABASE_URL to a disposable PostgreSQL server.")]
    public Task AnswersQuestionsAboutTheTablesOfADatabase() => TemplateDatabase.RunFreshAsync(Admin!, static async database =>
    {
        await TemplateDatabase.ExecuteAsync(database, """
            create schema shop;
            create table shop.orders (id bigint primary key, note text, sent_at timestamptz);
            insert into shop.orders values (1, 'first', null), (2, null, now());
            """).ConfigureAwait(false);
        var connection = new DatabaseConnection("default", Driver, Driver.CreateDataSource(PostgresConnectionOptions.FromConnectionString("default", database)));
        await using var lifetime = connection.ConfigureAwait(false);

        var tables = await connection.QueryAsync(Driver.ListTables, static row => (row.GetString(0), row.GetString(1)), Token).ConfigureAwait(false);
        Assert.Equal([("shop", "orders")], tables);

        var rows = await connection.QueryAsync(Driver.ReadAsText("shop", "orders"), static row => row.GetString(0), Token).ConfigureAwait(false);
        Assert.Equal("(1,first,)", rows[0]);

        Assert.True(await ExistsAsync(connection, "id", "1").ConfigureAwait(false));
        Assert.False(await ExistsAsync(connection, "id", "junk").ConfigureAwait(false));
        Assert.True(await ExistsAsync(connection, "id", 1, new DatabaseLookupFilter("sent_at", null)).ConfigureAwait(false));
        Assert.False(await ExistsAsync(connection, "id", 1, new DatabaseLookupFilter("note", "first", Negate: true)).ConfigureAwait(false));
    }, Token);

    private static Task<bool> ExistsAsync(DatabaseConnection connection, string column, object value, params DatabaseLookupFilter[] filters) =>
        Driver.ExistsAsync(connection, new DatabaseLookup("shop.orders", column, value, filters), Token);

    private static async Task<string?> ReadNameAsync(PostgresConnectionOptions central, DatabaseTarget target)
    {
        var connection = new DatabaseConnection("other", Driver, Driver.CreateDataSource(Driver.ForDatabase(central, target)));
        await using var lifetime = connection.ConfigureAwait(false);
        return await connection.ScalarAsync<string>($"select current_database()", Token).ConfigureAwait(false);
    }
}
