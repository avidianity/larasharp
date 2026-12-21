using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Testing;
using Larasharp.Tests.Support.Database;
using Xunit;

namespace Larasharp.Tests.Integration.Database;

[Trait("Category", "Integration")]
public sealed partial class DatabaseTypedQueriesTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [SqlRow]
    private sealed partial record WidgetRow(
        int Id,
        string DisplayName,
        [SqlColumn("meta")] string? Metadata,
        int? Priority);

    [SqlRow]
    private sealed partial record StrictPriorityRow(int Id, int Priority);

    [SqlRow]
    private sealed partial record WrongTypeRow(string Id);

    [SqlRow]
    private sealed partial record MissingColRow(int DoesNotExist);

    [Fact(SkipUnless = nameof(DatabaseTests.Configured), SkipType = typeof(DatabaseTests), Skip = "Set TEST_DATABASE_URL to a disposable PostgreSQL server.")]
    public Task SqlRowJsonbOnWriteMultipleResultSetsAndSchemaVerifierWorkAgainstPostgres() =>
        RunIsolatedWithTempAsync("typed queries ", VerifyTypedQueriesAsync);

    private static async Task VerifyTypedQueriesAsync(string database, DirectoryInfo temp)
    {
        var queries = temp.CreateSubdirectory("queries");
        await File.WriteAllTextAsync(Path.Combine(queries.FullName, "widgets_by_min.sql"),
            "select id, display_name, meta::text as meta, priority from widgets where id >= @min order by id;", Token).ConfigureAwait(true);

        var drivers = new Dictionary<string, IDatabaseDriver>(StringComparer.Ordinal) { ["pgsql"] = new PostgresDatabaseDriver() };
        var options = DatabaseConnectionOptions.FromConnectionString("default", "pgsql", database);
        var manager = new DatabaseManager(drivers, options, temp.FullName);
        await using var managerLifetime = manager.ConfigureAwait(true);
        var db = manager.Connection();

        await db.ExecuteAsync(SqlQuery.Raw("""
            create table widgets(
                id int primary key,
                display_name text not null,
                meta jsonb,
                priority int
            );
            """), Token).ConfigureAwait(true);

        var inserted = await db.OnWrite().QuerySingleAsync<WidgetRow>(
            $"insert into widgets(id, display_name, meta, priority) values ({1}, {"alpha"}, {SqlQuery.Jsonb("{\"tier\":1}")}, {10}) returning id, display_name, meta::text as meta, priority",
            Token).ConfigureAwait(true);
        Assert.Equal(1, inserted.Id);
        Assert.Equal("alpha", inserted.DisplayName);
        Assert.Contains("tier", inserted.Metadata, StringComparison.Ordinal);
        Assert.Equal(10, inserted.Priority);

        await db.ExecuteAsync(
            $"insert into widgets(id, display_name, meta, priority) values ({2}, {"beta"}, {SqlQuery.Jsonb(null)}, {(int?)null})",
            Token).ConfigureAwait(true);

        var where = SqlQuery.WhereAnd([
            SqlQuery.WhereIn(SqlQuery.Identifier("id"), [1, 2]),
            SqlQuery.From($"display_name <> {"gamma"}"),
        ]);
        var all = await db.QueryAsync<WidgetRow>(
            $"select id, display_name, meta::text as meta, priority from widgets where {where} order by id",
            Token).ConfigureAwait(true);
        Assert.Equal(2, all.Count);
        Assert.Null(all[1].Metadata);
        Assert.Null(all[1].Priority);

        Assert.Empty(await db.QueryAsync<WidgetRow>(
            $"select id, display_name, meta::text as meta, priority from widgets where {SqlQuery.WhereIn(SqlQuery.Identifier("id"), Array.Empty<int>())}",
            Token).ConfigureAwait(true));

        Assert.True(await db.ExistsAsync($"select 1 from widgets where id = {1}", Token).ConfigureAwait(true));
        Assert.False(await db.ExistsAsync($"select 1 from widgets where id = {99}", Token).ConfigureAwait(true));
        Assert.Equal(1, (await db.QueryFirstAsync<WidgetRow>($"select id, display_name, meta::text as meta, priority from widgets order by id", Token).ConfigureAwait(true)).Id);
        Assert.Null(await db.QuerySingleOrDefaultAsync<WidgetRow>($"select id, display_name, meta::text as meta, priority from widgets where id = {99}", Token).ConfigureAwait(true));

        var (page, total) = await db.QueryMultipleAsync(
            [
                SqlQuery.From($"select id, display_name, meta::text as meta, priority from widgets order by id limit {1}"),
                SqlQuery.Raw("select count(*) from widgets"),
            ],
            async (grid, ct) => (await grid.ReadAsync<WidgetRow>(ct).ConfigureAwait(false), await grid.ReadScalarAsync<long>(ct).ConfigureAwait(false)),
            Token).ConfigureAwait(true);
        Assert.Single(page);
        Assert.Equal(2L, total);

        await SqlSchemaVerifier.VerifyAsync<WidgetRow>(
            db,
            $"select id, display_name, meta::text as meta, priority from widgets where id = {0}",
            Token).ConfigureAwait(true);
        await SqlSchemaVerifier.VerifyFileAsync<WidgetRow>(
            db,
            "widgets_by_min",
            [("min", 0)],
            temp.FullName,
            Token).ConfigureAwait(true);
        await SqlSchemaVerifier.VerifyFileAsync(
            db,
            "widgets_by_min",
            [("min", 0)],
            [("id", typeof(int)), ("display_name", typeof(string)), ("meta", typeof(string)), ("priority", typeof(int))],
            temp.FullName,
            Token).ConfigureAwait(true);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            SqlSchemaVerifier.VerifyAsync<StrictPriorityRow>(db, $"select id, priority from widgets", Token)).ConfigureAwait(true);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            SqlSchemaVerifier.VerifyAsync<WrongTypeRow>(db, $"select id from widgets", Token)).ConfigureAwait(true);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            SqlSchemaVerifier.VerifyAsync<MissingColRow>(db, $"select id from widgets", Token)).ConfigureAwait(true);

        var fromFile = await db.QueryFileAsync<WidgetRow>("widgets_by_min", [("min", 2)], Token).ConfigureAwait(true);
        Assert.Single(fromFile);
        Assert.Equal("beta", fromFile[0].DisplayName);

        var migrations = temp.CreateSubdirectory("migrations");
        await File.WriteAllTextAsync(Path.Combine(migrations.FullName, "20260101000001_seed_items.sql"), """
            -- +migrate Up
            create table seed_items(id int primary key, label text not null);
            -- +migrate Down
            drop table seed_items;
            """, Token).ConfigureAwait(true);
        var seeders = new Dictionary<string, ISeeder>(StringComparer.Ordinal) { ["ItemSeeder"] = new ItemSeeder() };
        var fresh = await MigrationCommand.RunAsync(
            ["migrate:fresh", "--no-history-check", "--seed", "--class=ItemSeeder"],
            database, "testing", temp.FullName, options: null, seeders, Token).ConfigureAwait(true);
        Assert.Contains("Seeded: ItemSeeder", fresh, StringComparison.Ordinal);

        var refreshed = await MigrationCommand.RunAsync(
            ["migrate:refresh", "--no-history-check", "--seed", "--class=ItemSeeder"],
            database, "testing", temp.FullName, options: null, seeders, Token).ConfigureAwait(true);
        Assert.Contains("Rolled back: 20260101000001_seed_items.sql", refreshed, StringComparison.Ordinal);
        Assert.Contains("Seeded: ItemSeeder", refreshed, StringComparison.Ordinal);
    }

    private static Task RunIsolatedWithTempAsync(string prefix, Func<string, DirectoryInfo, Task> work) =>
        TemplateDatabase.RunAsync(Environment.GetEnvironmentVariable("TEST_DATABASE_URL")!, async database =>
        {
            var temp = Directory.CreateTempSubdirectory(prefix);
            try
            {
                await work(database, temp).ConfigureAwait(true);
            }
            finally
            {
                temp.Delete(true);
            }
        }, Token);

    private sealed class ItemSeeder : ISeeder
    {
        public Task SeedAsync(IDatabaseConnection connection, CancellationToken cancellationToken = default) =>
            connection.ExecuteAsync($"insert into seed_items(id, label) values ({1}, {"seeded"})", cancellationToken);
    }
}
