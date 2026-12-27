using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Tests.Support.Database;
using Xunit;

namespace Larasharp.Tests.Unit.Database.Drivers;

/// <summary>A driver that implements only what it must, for a database without savepoints.</summary>
public sealed class SmallDriverTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task LookupInATransactionNeedsNoSavepoint()
    {
        using var source = new FakeDbDataSource("small") { SupportsSavepoints = false, ScalarProvider = static _ => true };
        var connection = new DatabaseConnection("default", CreateDriver(source), source);
        await using var lifetime = connection.ConfigureAwait(true);

        await connection.TransactionAsync(async _ =>
        {
            Assert.True(await DatabaseLookupQuery.RunAsync(connection, SqlQuery.Raw("select 1"), Token).ConfigureAwait(true));
            source.FailureProvider = static _ => new InvalidOperationException("refused");
            await Assert.ThrowsAsync<InvalidOperationException>(() => DatabaseLookupQuery.RunAsync(connection, SqlQuery.Raw("select 2"), Token)).ConfigureAwait(true);
            source.FailureProvider = null;
            await connection.ExecuteAsync(SqlQuery.Raw("select 3"), Token).ConfigureAwait(true);
        }, cancellationToken: Token).ConfigureAwait(true);

        Assert.Equal(["select 1", "select 2", "select 3"], source.ExecutedSql);
        Assert.Equal(1, source.CreatedConnections);
    }

    [Fact]
    public void MissingMembersNameThemselvesAndTheDriver()
    {
        using var source = new FakeDbDataSource("small");
        IDatabaseDriver driver = CreateDriver(source);

        Assert.Equal("The database driver 'fake' does not implement ListTables.", Assert.Throws<NotSupportedException>(() => driver.ListTables).Message);
        Assert.Equal(
            "The database driver 'fake' does not implement ReadAsText.",
            Assert.Throws<NotSupportedException>(() => driver.ReadAsText("main", "items")).Message);
    }

    [Fact]
    public void OnlyTheExactTypeFitsAColumnByDefault()
    {
        using var source = new FakeDbDataSource("small");
        IDatabaseDriver driver = CreateDriver(source);
        var column = new StubColumn("total", typeof(long), "bigint");

        Assert.Null(driver.ColumnProblem(column, null));
        Assert.Null(driver.ColumnProblem(column, typeof(long)));
        Assert.Equal("Column 'total' expected Int32, got Int64.", driver.ColumnProblem(column, typeof(int)));
        Assert.Equal(
            "The database driver 'fake' does not report a type for column 'total'.",
            driver.ColumnProblem(new StubColumn("total", null, "unknown"), null));
    }

    private static FakeDbDataSource.FakeDriver CreateDriver(FakeDbDataSource source) => new((_, _) => source);
}
