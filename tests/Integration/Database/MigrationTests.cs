using Larasharp.Framework.Cache;
using Larasharp.Framework.Cache.Drivers;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Testing;
using Larasharp.Tests.Support.Database;
using Npgsql;
using Xunit;

namespace Larasharp.Tests.Integration.Database;

[Trait("Category", "Integration")]
public sealed class MigrationTests
{
    [Fact(SkipUnless = nameof(DatabaseTests.Configured), SkipType = typeof(DatabaseTests), Skip = "Set TEST_DATABASE_URL to a disposable PostgreSQL server.")]
    public Task ForwardBatches() => RunIsolatedAsync(VerifyAsync);

    private static Task RunIsolatedAsync(Func<string, Task> check) =>
        TemplateDatabase.RunAsync(Environment.GetEnvironmentVariable("TEST_DATABASE_URL")!,
            check, TestContext.Current.CancellationToken);

    private static async Task VerifyAsync(string database)
    {
        var directory = Directory.CreateTempSubdirectory("migration tests ");
        var token = TestContext.Current.CancellationToken;
        Task<string> Run(params string[] args) => RunCommand(args, database, directory, token);

        try
        {
            var migrations = CreateMigrationsDir(directory);
            foreach (var file in Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "database", "migrations", "pgsql")))
                File.Copy(file, Path.Combine(migrations.FullName, Path.GetFileName(file)));
            var first = await Run("migrate").ConfigureAwait(true);
            Assert.Equal(first, await Run("migrate:fresh").ConfigureAwait(true));
            var reset = await Run("migrate:reset").ConfigureAwait(true);
            Assert.Contains("Rolled back: 20260101000000_history.sql", reset, StringComparison.Ordinal);
            Assert.Equal(first, await Run("migrate").ConfigureAwait(true));
            Assert.Contains(first, await Run("migrate:refresh").ConfigureAwait(true), StringComparison.Ordinal);
            var queries = directory.CreateSubdirectory(Path.Combine("queries", "pgsql"));
            await File.WriteAllTextAsync(Path.Combine(queries.FullName, "seed.sql"), "select 1;", token).ConfigureAwait(true);
            await Run("db:seed").ConfigureAwait(true);
            var name = await Run("make:migration", "sample").ConfigureAwait(true);
            var filePath = Path.Combine(directory.FullName, "migrations", "pgsql", name);
            const string create = "create table sample(id int primary key);";
            await File.WriteAllTextAsync(filePath, create, token).ConfigureAwait(true);
            Assert.Contains(name + " pending", await Run("migrate:status").ConfigureAwait(true), StringComparison.Ordinal);
            await Assert.ThrowsAsync<InvalidOperationException>(() => Run("migrate")).ConfigureAwait(true);
            await File.WriteAllTextAsync(filePath, create + "select 1/0;", token).ConfigureAwait(true);
            await Assert.ThrowsAsync<PostgresException>(() => Run("migrate")).ConfigureAwait(true);
            await File.WriteAllTextAsync(filePath, create + """
                create trigger capture after insert or update or delete on sample
                for each row execute function history.capture();
                insert into sample values (1);
                """, token).ConfigureAwait(true);
            var second = await Run("migrate").ConfigureAwait(true);
            Assert.Contains(name + " 2", second, StringComparison.Ordinal);
            Assert.Equal(second, await Run("migrate").ConfigureAwait(true));
            await File.AppendAllTextAsync(filePath, "-- changed", token).ConfigureAwait(true);
            await Assert.ThrowsAsync<InvalidDataException>(() => Run("migrate")).ConfigureAwait(true);
            File.Delete(filePath);
            await Assert.ThrowsAsync<InvalidDataException>(() => Run("migrate")).ConfigureAwait(true);
        }
        finally
        {
            directory.Delete(true);
        }
    }

    [Fact(SkipUnless = nameof(DatabaseTests.Configured), SkipType = typeof(DatabaseTests), Skip = "Requires PostgreSQL")]
    public Task CacheInitializationAllowsLaterMigrations() =>
        RunIsolatedAsync(VerifyCacheAsync);

    private static async Task VerifyCacheAsync(string database)
    {
        var central = new CentralPostgres(database);
        await using var lifetime = central.ConfigureAwait(true);
        var backend = new DatabaseCache(central.Files);
        var migration = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "database", "migrations", "pgsql", "20261227000000_cache.sql"),
            TestContext.Current.CancellationToken).ConfigureAwait(true);
        await TemplateDatabase.ExecuteAsync(database, migration.Split("-- +migrate Down", StringSplitOptions.None)[0]).ConfigureAwait(true);
        await backend.InitializeAsync().ConfigureAwait(true);
        var cache = new CacheStore(backend, "reset-test", () => DateTimeOffset.UnixEpoch);
        await cache.PutAsync("survivor", "kept", TimeSpan.FromMinutes(5)).ConfigureAwait(true);

        var token = TestContext.Current.CancellationToken;
        var result = await PostgresMigrations.RunAsync(["migrate"], database, "testing",
            cancellationToken: token).ConfigureAwait(true);
        Assert.Contains("history.sql", result, StringComparison.Ordinal);

        var reset = await PostgresMigrations.RunAsync(["migrate:reset"], database, "testing",
            cancellationToken: token).ConfigureAwait(true);
        Assert.Contains("Rolled back: 20260101000001_jobs.sql", reset, StringComparison.Ordinal);
        Assert.Equal("kept", await cache.GetAsync("survivor").ConfigureAwait(true));
    }

    [Fact(SkipUnless = nameof(DatabaseTests.Configured), SkipType = typeof(DatabaseTests), Skip = "Requires PostgreSQL")]
    public Task SupportsRollbackResetRefreshWipeNoTransactionAndSchemaVerification() =>
        RunIsolatedAsync(VerifyExtendedMigrationsAsync);

    private static async Task VerifyExtendedMigrationsAsync(string database)
    {
        var directory = Directory.CreateTempSubdirectory("migration ext ");
        var token = TestContext.Current.CancellationToken;
        Task<string> Run(params string[] args) => RunCommand(args, database, directory, token);

        try
        {
            var migrations = CreateMigrationsDir(directory);
            var first = Path.Combine(migrations.FullName, "20260101000001_notes.sql");
            await File.WriteAllTextAsync(first, """
                -- +migrate Up
                create table notes(id int primary key, title text not null, body text);
                -- +migrate Down
                drop table notes;
                """, token).ConfigureAwait(true);

            // Start from a clean schema without history triggers required.
            Assert.Equal("Wiped", await Run("db:wipe").ConfigureAwait(true));
            var pretend = await Run("migrate", "--pretend", "--no-history-check").ConfigureAwait(true);
            Assert.Contains("-- [pretend] 20260101000001_notes.sql", pretend, StringComparison.Ordinal);
            Assert.Contains("20260101000001_notes.sql 1", await Run("migrate", "--no-history-check").ConfigureAwait(true), StringComparison.Ordinal);

            // Non-transactional DDL: CREATE INDEX CONCURRENTLY fails inside a transaction block.
            var indexMigration = Path.Combine(migrations.FullName, "20260101000002_notes_title_idx.sql");
            await File.WriteAllTextAsync(indexMigration, """
                -- +migrate NoTransaction
                -- +migrate Up
                create index concurrently idx_notes_title on notes(title);
                -- +migrate Down
                drop index concurrently idx_notes_title;
                """, token).ConfigureAwait(true);
            Assert.Contains("20260101000002_notes_title_idx.sql 2", await Run("migrate", "--no-history-check").ConfigureAwait(true), StringComparison.Ordinal);

            // Verify schema with CommandBehavior.SchemaOnly and DatabaseQueryRecorder.
            var drivers = new Dictionary<string, IDatabaseDriver>(StringComparer.Ordinal) { ["pgsql"] = new PostgresDatabaseDriver() };
            var manager = new DatabaseManager(drivers, PostgresConnectionOptions.FromConnectionString("default", database));
            await using (manager.ConfigureAwait(true))
            {
                using var recorder = new DatabaseQueryRecorder(manager);
                var db = manager.Connection();
                var columns = await SqlSchemaVerifier.VerifyAsync(
                    db,
                    $"select id, title, body from notes where id = {1}",
                    [("id", typeof(int)), ("title", typeof(string)), ("body", typeof(string))],
                    token).ConfigureAwait(true);
                Assert.False(columns[0].AllowNull);
                Assert.False(columns[1].AllowNull);
                Assert.True(columns[2].AllowNull);

                Assert.Equal(0L, await db.ScalarAsync<long>(SqlQuery.Raw("select count(*) from notes"), token).ConfigureAwait(true));
                recorder.AssertQueryCount(1);
                recorder.AssertNoFailures();
                recorder.AssertExecuted("select count(*) from notes");
            }

            // Roll back non-transactional index, then refresh all migrations.
            Assert.Equal("Rolled back: 20260101000002_notes_title_idx.sql", await Run("migrate:rollback").ConfigureAwait(true));
            var pretendRefresh = await Run("migrate:refresh", "--pretend", "--no-history-check").ConfigureAwait(true);
            Assert.Contains("-- [pretend rollback] 20260101000001_notes.sql", pretendRefresh, StringComparison.Ordinal);
            Assert.Contains("-- [pretend] 20260101000002_notes_title_idx.sql", pretendRefresh, StringComparison.Ordinal);
            var refreshed = await Run("migrate:refresh", "--no-history-check").ConfigureAwait(true);
            Assert.Contains("Rolled back: 20260101000001_notes.sql", refreshed, StringComparison.Ordinal);
            Assert.Contains("20260101000002_notes_title_idx.sql 1", refreshed, StringComparison.Ordinal);

            var seeded = await PostgresMigrations.RunAsync(
                ["db:seed", "--class=NotesSeeder"],
                database,
                "testing",
                directory.FullName,
                options: null,
                seeders: new Dictionary<string, ISeeder>(StringComparer.Ordinal) { ["NotesSeeder"] = new NotesSeeder() },
                token).ConfigureAwait(true);
            Assert.Equal("Seeded: NotesSeeder", seeded);
            Assert.Contains("Rolled back: 20260101000002_notes_title_idx.sql", await Run("migrate:reset").ConfigureAwait(true), StringComparison.Ordinal);
        }
        finally
        {
            directory.Delete(true);
        }
    }

    [Fact(SkipUnless = nameof(DatabaseTests.Configured), SkipType = typeof(DatabaseTests), Skip = "Requires PostgreSQL")]
    public Task PreflightProtectsPostgresDataOnWrongCaseEmptyFolderEmptySeedAndTransactionControl() =>
        RunIsolatedAsync(VerifyPostgresPreflightAsync);

    private static async Task VerifyPostgresPreflightAsync(string database)
    {
        var directory = Directory.CreateTempSubdirectory("pg preflight ");
        var token = TestContext.Current.CancellationToken;
        try
        {
            var migrations = CreateMigrationsDir(directory);
            var initPath = Path.Combine(migrations.FullName, "20260101000001_items.sql");
            await File.WriteAllTextAsync(initPath, """
                -- +migrate Up
                create table items(id int primary key, name text not null);
                create or replace function touch_items() returns void language plpgsql as $$
                begin
                    perform 1;
                end;
                $$;
                -- +migrate Down
                drop function touch_items();
                drop table items;
                """, token).ConfigureAwait(true);

            Assert.Equal("Wiped", await RunCommand(["db:wipe"], database, directory, token).ConfigureAwait(true));
            await RunCommand(["migrate", "--no-history-check"], database, directory, token).ConfigureAwait(true);
            var source = NpgsqlDataSource.Create(database);
            await using (source.ConfigureAwait(true))
            {
                var insert = source.CreateCommand("insert into items(id, name) values (1, 'keep')");
                await using (insert.ConfigureAwait(true))
                    await insert.ExecuteNonQueryAsync(token).ConfigureAwait(true);
            }

            // 1. A wrong-case PGSQL/ folder fails migrate:fresh without wiping. The second move is needed because macOS and Windows ignore case.
            var parked = Path.Combine(directory.FullName, "parked");
            var wrongCase = Path.Combine(directory.FullName, "migrations", "PGSQL");
            Directory.Move(migrations.FullName, parked);
            Directory.Move(parked, wrongCase);
            await Assert.ThrowsAsync<InvalidOperationException>(() => RunCommand(["migrate:fresh", "--no-history-check"], database, directory, token)).ConfigureAwait(true);
            Assert.Equal("keep", await ReadPostgresItemAsync(database, token).ConfigureAwait(true));
            Directory.Move(wrongCase, parked);
            Directory.Move(parked, migrations.FullName);

            // 2. Empty comment-only seed.sql fails migrate:fresh --seed without wiping.
            var queries = directory.CreateSubdirectory(Path.Combine("queries", "pgsql"));
            await File.WriteAllTextAsync(Path.Combine(queries.FullName, "seed.sql"), "-- comment only\n", token).ConfigureAwait(true);
            await Assert.ThrowsAsync<InvalidOperationException>(() => RunCommand(["migrate:fresh", "--seed", "--no-history-check"], database, directory, token)).ConfigureAwait(true);
            Assert.Equal("keep", await ReadPostgresItemAsync(database, token).ConfigureAwait(true));

            // 3. Top-level BEGIN; in transactional migration fails migrate:fresh without wiping.
            var txFile = Path.Combine(migrations.FullName, "20260102000000_tx.sql");
            await File.WriteAllTextAsync(txFile, "BEGIN; create table bad(id int); COMMIT;", token).ConfigureAwait(true);
            await Assert.ThrowsAsync<InvalidOperationException>(() => RunCommand(["migrate:fresh", "--no-history-check"], database, directory, token)).ConfigureAwait(true);
            Assert.Equal("keep", await ReadPostgresItemAsync(database, token).ConfigureAwait(true));
            File.Delete(txFile);

            // 4. Empty active folder refuses migrate:fresh mentioning db:wipe without wiping.
            File.Delete(initPath);
            var emptyErr = await Assert.ThrowsAsync<InvalidOperationException>(() => RunCommand(["migrate:fresh", "--no-history-check"], database, directory, token)).ConfigureAwait(true);
            Assert.Contains("db:wipe", emptyErr.Message, StringComparison.Ordinal);
            Assert.Equal("keep", await ReadPostgresItemAsync(database, token).ConfigureAwait(true));
        }
        finally
        {
            directory.Delete(true);
        }
    }

    private static async Task<string?> ReadPostgresItemAsync(string database, CancellationToken token)
    {
        var source = NpgsqlDataSource.Create(database);
        await using var sourceLifetime = source.ConfigureAwait(true);
        var cmd = source.CreateCommand("select name from items where id = 1");
        await using var cmdLifetime = cmd.ConfigureAwait(true);
        return (string?)await cmd.ExecuteScalarAsync(token).ConfigureAwait(true);
    }

    private static Task<string> RunCommand(string[] args, string database, DirectoryInfo directory, CancellationToken token) =>
        PostgresMigrations.RunAsync(args, database, "testing", directory.FullName, token);

    private static DirectoryInfo CreateMigrationsDir(DirectoryInfo directory) =>
        directory.CreateSubdirectory(Path.Combine("migrations", "pgsql"));

    private sealed class NotesSeeder : ISeeder
    {
        public Task SeedAsync(IDatabaseConnection connection, CancellationToken cancellationToken = default) =>
            connection.ExecuteAsync($"insert into notes(id, title, body) values ({1}, {"hello"}, {"world"})", cancellationToken);
    }
}
