using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Drivers;
using Microsoft.Data.Sqlite;
using Npgsql;
using Xunit;

namespace Larasharp.Tests.Unit.Database;

public sealed class SqliteDataSourceTests
{
    [Fact]
    public async Task ResetIgnoresForeignAndClosedConnections()
    {
        using var source = (SqliteDataSource)new SqliteDatabaseDriver().CreateDataSource(SqliteTestFixture.CreateOptions(":memory:"));
        using var foreign = new NpgsqlConnection();
        using var closed = new SqliteConnection("Data Source=:memory:");
        await source.ResetConnectionAsync(foreign);
        await source.ResetConnectionAsync(closed);
        Assert.False(SqliteDataSource.HasOpenTransaction(foreign));
        Assert.False(SqliteDataSource.HasOpenTransaction(closed));
        Assert.Equal(System.Data.ConnectionState.Closed, closed.State);
    }

    [Theory]
    [InlineData(true, 1L)]
    [InlineData(false, 0L)]
    public async Task ForeignKeySettingReachesEachConnection(bool enabled, long expected)
    {
        var options = SqliteTestFixture.CreateOptions(":memory:") with { ForeignKeys = enabled };
        using var source = (SqliteDataSource)new SqliteDatabaseDriver().CreateDataSource(options);
        using var connection = await source.OpenConnectionAsync(TestContext.Current.CancellationToken);
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA foreign_keys;";
        Assert.Equal(expected, await command.ExecuteScalarAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public void RelativePathWithoutABasePathStartsAtTheCurrentDirectory()
    {
        using var source = (SqliteDataSource)new SqliteDatabaseDriver().CreateDataSource(SqliteTestFixture.CreateOptions("relative.sqlite"));
        Assert.Contains(Path.Combine(Directory.GetCurrentDirectory(), "relative.sqlite"), source.ConnectionString, StringComparison.Ordinal);
    }
}
