using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Support;
using Larasharp.Framework.Testing;
using Larasharp.Tests.Support.Database;
using Microsoft.Data.Sqlite;
using Xunit;

namespace Larasharp.Tests.Unit.Database;

public sealed partial class SqliteUlidTests
{
    [SqlRow]
    private sealed partial record SqliteUlidRow(Ulid Id, Ulid? ParentId, string Label);

    [Fact]
    public Task SqliteRoundTripsUlidParametersScalarsSqlRowReaderAndVerifier() =>
        UlidDatabaseTestHelper.VerifyRoundTripAsync(
            new SqliteDatabaseDriver(),
            new DatabaseConnectionOptions("default", "sqlite", "", 0, ":memory:", "", new Secret("")),
            "create table ulid_items (id text primary key not null, parent_id text null, label text not null);",
            static (id, parent, label) => new SqliteUlidRow(id, parent, label),
            static (db, id) => SqlSchemaVerifier.VerifyAsync<SqliteUlidRow>(
                db, SqlQuery.From($"select id, parent_id, label from ulid_items where id = {id}"), TestContext.Current.CancellationToken),
            TestContext.Current.CancellationToken);

    [Fact]
    public void SqliteDriverDescribesBlankAndPathTaggedErrors()
    {
        var blank = new SqliteException("", 1);
        Assert.Equal("Database command failed: SQLite Error 1.", SqliteDatabaseDriver.DescribeError(blank));

        var tagged = new SqliteException("failed at /tmp/demo.db", 19);
        tagged.Data[SqliteDataSource.DatabasePathKey] = "/tmp/demo.db";
        Assert.Contains("<path>", SqliteDatabaseDriver.DescribeError(tagged), StringComparison.Ordinal);
    }
}
