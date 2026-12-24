using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Database.Migrations;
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

    [Fact]
    public async Task SqliteMemoryOptionsResetAndNestedMigrationLockBehaveSafely()
    {
        var ct = TestContext.Current.CancellationToken;
        var driver = new SqliteDatabaseDriver();
        var options = new DatabaseConnectionOptions("mem", "sqlite", "", 0, ":memory:", "", new Secret(""))
        {
            JournalMode = "MEMORY",
            Synchronous = "NORMAL",
            BusyTimeoutMilliseconds = 500,
        };
        var dataSource = (SqliteDataSource)driver.CreateDataSource(options);
        await using (dataSource.ConfigureAwait(true))
        {
            using var closed = new SqliteConnection(dataSource.ConnectionString);
            Assert.False(SqliteDataSource.HasOpenTransaction(closed));
            await dataSource.ResetConnectionAsync(closed).ConfigureAwait(true);

            var conn = await dataSource.OpenConnectionAsync(ct).ConfigureAwait(true);
            await using (conn.ConfigureAwait(true))
            {
                Assert.False(SqliteDataSource.HasOpenTransaction(conn));
                using var cmd = conn.CreateCommand();
                var p = cmd.CreateParameter();
                driver.BindParameter(p, 0, new SqlParameter(Ulid.New(), System.Data.DbType.String));
                Assert.Equal(System.Data.DbType.String, p.DbType);
                Assert.False(SqlitePragmaGuard.SetsForeignKeys("select 1; pragma"));
                Assert.True(SqlitePragmaGuard.SetsForeignKeys("pragma main.foreign_keys = on"));
            }
        }

        // In-memory WAL request is safely ignored while template connection string options are preserved
        var walMem = DatabaseConnectionOptions.FromConnectionString("walmem", "sqlite", "Data Source=:memory:;Foreign Keys=True");
        walMem = walMem with { JournalMode = "WAL", ForeignKeys = false };
        var walSource = (SqliteDataSource)driver.CreateDataSource(walMem);
        await using (walSource.ConfigureAwait(true))
        {
            var conn = await walSource.OpenConnectionAsync(ct).ConfigureAwait(true);
            await using (conn.ConfigureAwait(true))
                Assert.False(SqliteDataSource.HasOpenTransaction(conn));
        }

        var temp = Directory.CreateTempSubdirectory("sqlite_ulid_lock_");
        try
        {
            var nestedDb = Path.Combine(temp.FullName, "missing_a", "missing_b", "app.sqlite");
            var fileOptions = new DatabaseConnectionOptions("file", "sqlite", "", 0, nestedDb, "", new Secret(""));
            var fileSource = (SqliteDataSource)driver.CreateDataSource(fileOptions);
            await using (fileSource.ConfigureAwait(true))
            {
                await Assert.ThrowsAsync<FileNotFoundException>(() =>
                    SqliteMigrationLock.AcquireAsync(fileSource, ct)).ConfigureAwait(true);
                fileSource.EnsureDatabaseFileExists();
                using var handle = await SqliteMigrationLock.AcquireAsync(fileSource, ct).ConfigureAwait(true);
                Assert.True(File.Exists(nestedDb));
            }

            // ReadOnly file connection skips WAL initialization and query_only reset
            var readOnlyOptions = DatabaseConnectionOptions.FromConnectionString("ro", "sqlite", $"Data Source={nestedDb};Mode=ReadOnly");
            var readOnlySource = (SqliteDataSource)driver.CreateDataSource(readOnlyOptions);
            await using (readOnlySource.ConfigureAwait(true))
            {
                var conn = await readOnlySource.OpenConnectionAsync(ct).ConfigureAwait(true);
                await using (conn.ConfigureAwait(true))
                    Assert.False(SqliteDataSource.HasOpenTransaction(conn));
            }
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }
}
