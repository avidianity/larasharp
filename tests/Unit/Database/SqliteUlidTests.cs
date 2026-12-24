using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Support;
using Larasharp.Framework.Testing;
using Larasharp.Tests.Support.Database;
using Xunit;

namespace Larasharp.Tests.Unit.Database;

public sealed partial class SqliteUlidTests
{
    [SqlRow]
    private sealed partial record SqliteUlidRow(Ulid Id, Ulid? ParentId, string Label);

    [SqlRow]
    private sealed partial record GenericRow<T>(T Id);

    [Fact]
    public Task SqliteRoundTripsUlidParametersScalarsSqlRowReaderAndVerifier() =>
        UlidDatabaseTestHelper.VerifyRoundTripAsync(
            new SqliteDatabaseDriver(),
            new DatabaseConnectionOptions("default", "sqlite", "", 0, ":memory:", "", new Secret("")),
            "create table ulid_items (id text primary key not null, parent_id text null, label text not null);",
            static (id, parent, label) => new SqliteUlidRow(id, parent, label),
            static async (db, id) =>
            {
                await SqlSchemaVerifier.VerifyAsync<SqliteUlidRow>(
                    db, SqlQuery.From($"select id, parent_id, label from ulid_items where id = {id}"), TestContext.Current.CancellationToken).ConfigureAwait(false);
                var generic = await db.QuerySingleAsync<GenericRow<Ulid>>(
                    $"select id from ulid_items where id = {id}", TestContext.Current.CancellationToken).ConfigureAwait(false);
                Assert.Equal(id, generic.Id);
                var genericNull = await db.QuerySingleAsync<GenericRow<Ulid?>>(
                    $"select parent_id as id from ulid_items where id = {id}", TestContext.Current.CancellationToken).ConfigureAwait(false);
                Assert.Null(genericNull.Id);
            },
            TestContext.Current.CancellationToken);
}
