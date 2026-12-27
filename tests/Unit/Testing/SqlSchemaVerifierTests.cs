using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Support;
using Larasharp.Framework.Testing;
using Larasharp.Tests.Support.Core;
using Larasharp.Tests.Support.Database;
using System.Data.Common;
using Xunit;

namespace Larasharp.Tests.Unit.Testing;

public sealed class SqlSchemaVerifierTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task SqlSchemaVerifierInspectsSchemaAndDetectsMismatches()
    {
        using var source = new FakeDbDataSource("schema");
        var driver = new FakeDbDataSource.FakeDriver((_, _) => source);
        var db = new DatabaseConnection("schema", driver, source, ownsSources: false);
        await using var dbLifetime = db.ConfigureAwait(true);

        var columns = await SqlSchemaVerifier.VerifyAsync(
            db,
            $"select {1}",
            [("value", typeof(object))],
            Token).ConfigureAwait(true);
        Assert.Single(columns);
        Assert.Equal("value", columns[0].Name);
        Assert.Equal(typeof(object), columns[0].DataType);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            SqlSchemaVerifier.VerifyAsync(db, SqlQuery.Empty, cancellationToken: Token)).ConfigureAwait(true);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            SqlSchemaVerifier.VerifyAsync(db, SqlQuery.Raw("select 1"), [("a", typeof(object)), ("b", typeof(object))], Token)).ConfigureAwait(true);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            SqlSchemaVerifier.VerifyAsync(db, SqlQuery.Raw("select 1"), [("other", typeof(object))], Token)).ConfigureAwait(true);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            SqlSchemaVerifier.VerifyAsync(db, SqlQuery.Raw("select 1"), [("value", typeof(int))], Token)).ConfigureAwait(true);
    }

    [Fact]
    public async Task ParametersOfAFileGoThroughTheDriver()
    {
        using var workspace = new TempWorkspace();
        workspace.WriteFile("queries/acme/items.sql", "select id from items where id = @id and active = @active");
        workspace.WriteFile("acme.db", "");
        var driver = new RecordingDriver();
        var db = new DatabaseConnection("acme", driver, driver.CreateDataSource(new SqliteConnectionOptions("acme", workspace.PathOf("acme.db"))));
        await using var dbLifetime = db.ConfigureAwait(true);
        await db.ExecuteAsync(SqlQuery.Raw("create table items (id text not null, active integer not null)"), Token).ConfigureAwait(true);
        var id = Ulid.New();

        var columns = await SqlSchemaVerifier.VerifyFileAsync(
            db, "items", [("id", id), ("active", true)], [("id", typeof(string))], workspace.Root, Token).ConfigureAwait(true);

        Assert.Equal("id", Assert.Single(columns).Name);
        Assert.Equal([(0, id), (1, true)], driver.Bound);
    }

    [Fact]
    public void SqlColumnSchemaEqualityUsesOnlyNameDataTypeAndAllowNull()
    {
        var first = new SqlColumnSchema("created_at", typeof(DateTime), AllowNull: false);
        var second = new SqlColumnSchema("created_at", typeof(DateTime), AllowNull: false);

        Assert.Equal(first, second);
        Assert.Equal(first.GetHashCode(), second.GetHashCode());
        Assert.Equal(
            $"SqlColumnSchema {{ Name = created_at, DataType = {typeof(DateTime)}, AllowNull = False }}",
            first.ToString());
        Assert.Equal(3, typeof(SqlColumnSchema).GetProperties().Length);
    }

    private sealed class RecordingDriver() : DelegatingDatabaseDriver(new SqliteDatabaseDriver(), "acme")
    {
        internal List<(int Index, object? Value)> Bound { get; } = [];

        public override void BindParameter(DbParameter parameter, int index, object? value)
        {
            Bound.Add((index, value));
            base.BindParameter(parameter, index, value);
        }
    }
}
