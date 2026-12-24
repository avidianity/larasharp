using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Support;
using Larasharp.Framework.Testing;
using Larasharp.Tests.Support.Database;
using Xunit;

namespace Larasharp.Tests.Integration.Database;

[Trait("Category", "Integration")]
public sealed partial class PostgresUlidTests
{
    [SqlRow]
    private sealed partial record PostgresUlidRow(Ulid Id, Ulid? ParentId, string Label);

    [SqlRow]
    private sealed partial record GenericRow<T>(T Id);

    [SqlRow]
    private sealed partial record UlidArrayRow(Ulid Id, Ulid[] Tags);

    [Fact(SkipUnless = nameof(DatabaseTests.Configured), SkipType = typeof(DatabaseTests), Skip = "Set TEST_DATABASE_URL to a disposable PostgreSQL server.")]
    public Task PostgresRoundTripsUlidColumnsParametersSqlRowArraysAndIndexPlans() =>
        TemplateDatabase.RunAsync(
            Environment.GetEnvironmentVariable("TEST_DATABASE_URL")!,
            static database => UlidDatabaseTestHelper.VerifyRoundTripAsync(
                new PostgresDatabaseDriver(),
                DatabaseConnectionOptions.FromConnectionString("default", "pgsql", database),
                "create table ulid_items (id text collate \"C\" primary key, parent_id text collate \"C\" null, label text not null);",
                static (id, parent, label) => new PostgresUlidRow(id, parent, label),
                static async (db, id) =>
                {
                    var ct = TestContext.Current.CancellationToken;
                    await SqlSchemaVerifier.VerifyAsync<PostgresUlidRow>(
                        db, SqlQuery.From($"select id, parent_id, label from ulid_items where id = {id}"), ct).ConfigureAwait(false);

                    // Generic [SqlRow] Gen<T> with Ulid and Ulid?
                    var generic = await db.QuerySingleAsync<GenericRow<Ulid>>($"select id from ulid_items where id = {id}", ct).ConfigureAwait(false);
                    Assert.Equal(id, generic.Id);
                    var genericNull = await db.QuerySingleAsync<GenericRow<Ulid?>>($"select parent_id as id from ulid_items where id = {id}", ct).ConfigureAwait(false);
                    Assert.Null(genericNull.Id);

                    // Ulid[], List<Ulid>, Ulid?[] parameters and [SqlRow] Ulid[]
                    var tag1 = Ulid.New();
                    var tag2 = Ulid.New();
                    Ulid[] tagArray = [tag1, tag2];
                    List<Ulid> tagList = [id, tag1];
                    Ulid?[] nullableArray = [tag1, null];

                    var foundByAny = await db.QueryAsync<GenericRow<Ulid>>($"select id from ulid_items where id = any({tagList})", ct).ConfigureAwait(false);
                    Assert.Single(foundByAny);
                    Assert.Equal(id, foundByAny[0].Id);

                    await db.ExecuteAsync(SqlQuery.Raw("create table ulid_tagged (id text collate \"C\" primary key, tags text[] not null, opt_tags text[] null);"), ct).ConfigureAwait(false);
                    await db.ExecuteAsync($"insert into ulid_tagged (id, tags, opt_tags) values ({id}, {tagArray}, {nullableArray})", ct).ConfigureAwait(false);

                    var taggedRow = await db.QuerySingleAsync<UlidArrayRow>($"select id, tags from ulid_tagged where id = {id}", ct).ConfigureAwait(false);
                    Assert.Equal(tagArray, taggedRow.Tags);
                    var optTags = await db.ScalarAsync<Ulid?[]>($"select opt_tags from ulid_tagged where id = {id}", ct).ConfigureAwait(false);
                    Assert.Equal(nullableArray, optTags);

                    var getOrNull = await db.QuerySingleAsync(
                        $"select tags, null::text[] as empty_tags from ulid_tagged where id = {id}",
                        static r => (Tags: r.GetOrNull<Ulid[]>(0), NamedTags: r.GetOrNull<Ulid[]>("tags"), Empty: r.GetOrNull<Ulid[]>(1)),
                        ct).ConfigureAwait(false);
                    Assert.Equal(tagArray, getOrNull.Tags);
                    Assert.Equal(tagArray, getOrNull.NamedTags);
                    Assert.Null(getOrNull.Empty);

                    // Verify EXPLAIN uses index condition for equality and cursor page on text collate "C"
                    var bulkIds = new Ulid[50];
                    for (var i = 0; i < bulkIds.Length; i++)
                    {
                        bulkIds[i] = Ulid.New();
                        await db.ExecuteAsync($"insert into ulid_items (id, parent_id, label) values ({bulkIds[i]}, {(Ulid?)null}, {"bulk"})", ct).ConfigureAwait(false);
                    }
                    await db.ExecuteAsync(SqlQuery.Raw("analyze ulid_items;"), ct).ConfigureAwait(false);

                    var target = bulkIds[25];
                    await db.TransactionAsync(async _ =>
                    {
                        await db.ExecuteAsync(SqlQuery.Raw("set local enable_seqscan = off;"), ct).ConfigureAwait(false);
                        var eqPlan = string.Join("\n", await db.QueryAsync($"explain (format text) select id from ulid_items where id = {target}", static r => r.GetString(0), ct).ConfigureAwait(false));
                        Assert.Contains("Index Cond:", eqPlan, StringComparison.Ordinal);
                        Assert.DoesNotContain("Seq Scan", eqPlan, StringComparison.Ordinal);

                        var cursorPlan = string.Join("\n", await db.QueryAsync($"explain (format text) select id from ulid_items where id > {target} order by id limit 10", static r => r.GetString(0), ct).ConfigureAwait(false));
                        Assert.Contains("Index Cond:", cursorPlan, StringComparison.Ordinal);
                        Assert.DoesNotContain("Seq Scan", cursorPlan, StringComparison.Ordinal);
                    }, cancellationToken: ct).ConfigureAwait(false);
                },
                TestContext.Current.CancellationToken),
            TestContext.Current.CancellationToken);
}
