using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Database.Migrations;
using Larasharp.Tests.Support.Core;
using Microsoft.Data.Sqlite;
using System.Data;
using System.Data.Common;
using Xunit;

namespace Larasharp.Tests.Unit.Database;

public sealed class SqliteEdgeCaseTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("PRAGMA foreign_keys", false)]
    [InlineData("PRAGMA foreign_keys -- = OFF", false)]
    [InlineData("PRAGMA foreign_keys /* = OFF", false)]
    [InlineData("PRAGMA main.", false)]
    [InlineData("PRAGMA", false)]
    [InlineData("SELECT 1; -- PRAGMA foreign_keys = OFF", false)]
    [InlineData("SELECT 1 -", false)]
    [InlineData("SELECT 'it''s PRAGMA foreign_keys = OFF'", false)]
    [InlineData("PRAGMA \"foreign\"\"keys\" = OFF", false)]
    [InlineData("PRAGMA /* why */ main . foreign_keys -- off\n = OFF", true)]
    [InlineData("SELECT a$b FROM t; pragma FOREIGN_KEYS(0)", true)]
    public void PragmaGuardFindsOnlyRealForeignKeyAssignments(string sql, bool expected) =>
        Assert.Equal(expected, SqlitePragmaGuard.SetsForeignKeys(sql));

    [Theory]
    [InlineData("SELECT 1; -- COMMIT", null)]
    [InlineData("SELECT 1; /* COMMIT", null)]
    [InlineData("SELECT 'a''; COMMIT'", null)]
    [InlineData("/* note */ commit", "COMMIT")]
    [InlineData("SELECT 1;\n-- done\nROLLBACK;", "ROLLBACK")]
    [InlineData("CREATE TEMPORARY TRIGGER t AFTER INSERT ON a BEGIN SELECT 1; END; SAVEPOINT s;", "SAVEPOINT")]
    public void TransactionGuardIgnoresCommentsAndStrings(string sql, string? expected) =>
        Assert.Equal(expected, SqlitePragmaGuard.FindTopLevelTransactionStatement(sql));

    [Fact]
    public async Task DisabledForeignKeysStayDisabledAfterAConnectionReset()
    {
        using var workspace = new TempWorkspace();
        var options = SqliteTestFixture.CreateOptions(workspace.PathOf("off.sqlite")) with { ForeignKeys = false };
        var source = (SqliteDataSource)new SqliteDatabaseDriver().CreateDataSource(options);
        await using var sourceLifetime = source.ConfigureAwait(false);
        source.EnsureDatabaseFileExists();
        var connection = await source.OpenConnectionAsync(Token);
        await using var connectionLifetime = connection.ConfigureAwait(false);

        Assert.Equal(0L, await ScalarAsync(connection, "PRAGMA foreign_keys;"));
        await ScalarAsync(connection, "PRAGMA foreign_keys = ON;");
        await source.ResetConnectionAsync(connection);
        Assert.Equal(0L, await ScalarAsync(connection, "PRAGMA foreign_keys;"));

        await connection.CloseAsync();
        await source.ResetConnectionAsync(connection);
        Assert.Equal(ConnectionState.Closed, connection.State);
    }

    [Fact]
    public void RelativeDatabasePathUsesTheBasePathOrTheCurrentDirectory()
    {
        using var workspace = new TempWorkspace();
        var options = SqliteTestFixture.CreateOptions("database/app.sqlite");

        Assert.Equal(
            Path.GetFullPath("database/app.sqlite", Directory.GetCurrentDirectory()),
            SqliteDatabaseDriver.ResolveKnownFilePath(options));
        Assert.Equal(
            workspace.PathOf("database", "app.sqlite"),
            SqliteDatabaseDriver.ResolveKnownFilePath(options with { BasePath = workspace.Root }));
    }

    [Fact]
    public void ConnectionsWithoutADatabaseAreRejected()
    {
        var driver = new SqliteDatabaseDriver();
        var blank = SqliteTestFixture.CreateOptions(" ");
        var noDataSource = DatabaseConnectionOptions.FromConnectionString("default", "sqlite", "Foreign Keys=True");

        Assert.Equal("DB_DATABASE", Assert.Throws<InvalidDataException>(() => driver.CreateDataSource(blank)).Message);
        Assert.Equal("DB_DATABASE", Assert.Throws<InvalidDataException>(() => driver.CreateDataSource(noDataSource)).Message);
        Assert.Null(SqliteDatabaseDriver.ResolveKnownFilePath(blank));
    }

    [Fact]
    public void DescribeErrorHandlesABlankMessageAndRedactsTheRecordedDatabasePath()
    {
        Assert.Equal(
            "Database command failed: SQLite Error 1.",
            SqliteDatabaseDriver.DescribeError(new SqliteException(" ", 1)));

        var error = new SqliteException("cannot read my data.sqlite", 1);
        error.Data[SqliteDataSource.DatabasePathKey] = "my data.sqlite";
        Assert.Equal("Database command failed: cannot read <path>", SqliteDatabaseDriver.DescribeError(error));
    }

    [Fact]
    public async Task MigrationLockTimesOutWhileAnotherProcessHoldsTheLockFile()
    {
        using var workspace = new TempWorkspace();
        var path = workspace.PathOf("locked.sqlite");
        var source = (SqliteDataSource)new SqliteDatabaseDriver().CreateDataSource(SqliteTestFixture.CreateOptions(path));
        await using var sourceLifetime = source.ConfigureAwait(false);
        source.EnsureDatabaseFileExists();

        using (new FileStream(path + ".migrate.lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
        {
            await Assert.ThrowsAsync<TimeoutException>(() =>
                SqliteMigrationLock.AcquireAsync(source, TimeSpan.FromMilliseconds(700), Token));
        }

        using var acquired = await SqliteMigrationLock.AcquireAsync(source, Token);
        await Assert.ThrowsAsync<TimeoutException>(() =>
            SqliteMigrationLock.AcquireAsync(source, TimeSpan.FromMilliseconds(20), Token));
    }

    [Fact]
    public async Task MemoryDatabaseMigrationLockAllowsOneHolder()
    {
        var source = (SqliteDataSource)new SqliteDatabaseDriver().CreateDataSource(SqliteTestFixture.CreateOptions(":memory:"));
        await using var sourceLifetime = source.ConfigureAwait(false);
        var first = await SqliteMigrationLock.AcquireAsync(source, Token);
        await Assert.ThrowsAsync<TimeoutException>(() =>
            SqliteMigrationLock.AcquireAsync(source, TimeSpan.FromMilliseconds(20), Token));

        first.Dispose();
        first.Dispose();
        using var second = await SqliteMigrationLock.AcquireAsync(source, TimeSpan.FromMilliseconds(20), Token);
        await Assert.ThrowsAsync<TimeoutException>(() =>
            SqliteMigrationLock.AcquireAsync(source, TimeSpan.FromMilliseconds(20), Token));
    }

    [Fact]
    public async Task HeldMigrationLockDoesNotCoverADatabaseInAMissingDirectory()
    {
        using var workspace = new TempWorkspace();
        var driver = new SqliteDatabaseDriver();
        var held = (SqliteDataSource)driver.CreateDataSource(SqliteTestFixture.CreateOptions(workspace.PathOf("held.sqlite")));
        await using var heldLifetime = held.ConfigureAwait(false);
        var missing = driver.CreateDataSource(SqliteTestFixture.CreateOptions(workspace.PathOf("a", "b", "held.sqlite")));
        await using var missingLifetime = missing.ConfigureAwait(false);
        held.EnsureDatabaseFileExists();

        await SqliteMigrationLock.RunWithLockAsync(held, _ =>
        {
            Assert.True(SqliteMigrationLock.IsHeldByCurrentFlow(held));
            Assert.False(SqliteMigrationLock.IsHeldByCurrentFlow(missing));
            return Task.FromResult(0);
        }, Token);
        Assert.False(SqliteMigrationLock.IsHeldByCurrentFlow(held));
    }

    private static async Task<object?> ScalarAsync(DbConnection connection, string sql)
    {
        var command = connection.CreateCommand();
        await using var lifetime = command.ConfigureAwait(false);
#pragma warning disable CA2100 // Every caller passes a constant.
        command.CommandText = sql;
#pragma warning restore CA2100
        return await command.ExecuteScalarAsync(Token).ConfigureAwait(false);
    }
}
