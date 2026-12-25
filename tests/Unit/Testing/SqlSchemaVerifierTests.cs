using Larasharp.Framework.Database;
using Larasharp.Framework.Testing;
using Larasharp.Tests.Support.Database;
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
}
