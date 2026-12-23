using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Testing;
using Larasharp.Tests.Support.Database;
using Xunit;

namespace Larasharp.Tests.Unit.Testing;

public sealed class DatabaseTestingHelpersTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task QueryRecorderTracksQueriesFailuresAndAssertions()
    {
        using var source = new FakeDbDataSource("main");
        var drivers = new Dictionary<string, IDatabaseDriver>(StringComparer.Ordinal)
        {
            ["fake"] = new FakeDbDataSource.FakeDriver((_, _) => source),
        };
        var manager = new DatabaseManager(drivers, DatabaseConnectionOptions.FromConnectionString("default", "fake", "cs"));
        await using var managerLifetime = manager.ConfigureAwait(true);

        using var recorder = new DatabaseQueryRecorder(manager);
        recorder.AssertNoQueries();
        var db = manager.Connection();
        await db.ExecuteAsync($"insert into orders values ({1})", Token).ConfigureAwait(true);
        await db.ScalarAsync<int>($"select {1}", Token).ConfigureAwait(true);

        Assert.Equal(2, recorder.Count);
        Assert.Equal(2, recorder.Queries.Count);
        Assert.Empty(recorder.Failed);
        recorder.AssertQueryCount(2);
        recorder.AssertNoFailures();
        recorder.AssertExecuted("insert into orders");
        recorder.AssertNotExecuted("delete from orders");
        Assert.Throws<InvalidOperationException>(recorder.AssertNoQueries);
        Assert.Throws<InvalidOperationException>(() => recorder.AssertQueryCount(1));
        Assert.Throws<InvalidOperationException>(() => recorder.AssertExecuted("delete from orders"));
        Assert.Throws<InvalidOperationException>(() => recorder.AssertNotExecuted("insert into orders"));

        source.FailureProvider = _ => new IOException("disk full");
        await Assert.ThrowsAsync<IOException>(() => db.ScalarAsync<int>($"select {2}", Token)).ConfigureAwait(true);
        Assert.Single(recorder.Failed);
        Assert.Throws<InvalidOperationException>(() => recorder.AssertNoFailures());

        recorder.Clear();
        Assert.Equal(0, recorder.Count);

        source.FailureProvider = null;
        recorder.Dispose();
        recorder.Dispose();
        await db.ScalarAsync<int>($"select {3}", Token).ConfigureAwait(true);
        Assert.Equal(0, recorder.Count);
    }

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
