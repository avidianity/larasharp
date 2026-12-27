using Larasharp.Framework.Configuration;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Migrations;
using Larasharp.Tests.Support.Core;
using Larasharp.Tests.Support.Database;
using Xunit;

namespace Larasharp.Tests.Unit.Database;

public sealed class MigrationRunnerTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ParsesMigrationDirectivesAndSupportsRollbackResetRefreshPretendNoTransactionAndSeeders()
    {
        var temp = Directory.CreateTempSubdirectory("larasharp-mig-");
        try
        {
            var migrations = temp.CreateSubdirectory(Path.Combine("migrations", "fake"));
            var queries = temp.CreateSubdirectory(Path.Combine("queries", "fake"));
            await File.WriteAllTextAsync(Path.Combine(queries.FullName, "seed.sql"), "select 1;", Token).ConfigureAwait(true);

            var dialect = new InMemoryDialect();
            var seeded = new List<string>();
            var seeders = new Dictionary<string, ISeeder>(StringComparer.Ordinal)
            {
                ["DatabaseSeeder"] = new RecordingSeeder("default", seeded),
                ["UsersSeeder"] = new RecordingSeeder("users", seeded),
            };
            using var source = new FakeDbDataSource("mig");
            var (db, runner) = CreateRunner(source, dialect, temp.FullName, seeders);
            await using var dbLifetime = db.ConfigureAwait(true);

            var firstPath = Path.Combine(migrations.FullName, "20260101000001_create_users.sql");
            await File.WriteAllTextAsync(firstPath, """
                -- +migrate Up
                create table users(id int primary key);
                -- +migrate Down
                drop table users;
                """, Token).ConfigureAwait(true);

            var pretend = await runner.MigrateAsync(new MigrationOptions(Pretend: true), Token).ConfigureAwait(true);
            Assert.Contains("-- [pretend] 20260101000001_create_users.sql", pretend, StringComparison.Ordinal);
            Assert.Contains("pending", await runner.StatusAsync(Token).ConfigureAwait(true), StringComparison.Ordinal);
            Assert.Equal("Nothing to rollback.", await runner.RollbackAsync(cancellationToken: Token).ConfigureAwait(true));

            var appliedFirst = await runner.MigrateAsync(new MigrationOptions(RequireHistoryTriggers: false), Token).ConfigureAwait(true);
            Assert.Contains("20260101000001_create_users.sql 1", appliedFirst, StringComparison.Ordinal);
            Assert.Equal("Nothing to migrate.", await runner.MigrateAsync(new MigrationOptions(Pretend: true), Token).ConfigureAwait(true));

            var secondPath = Path.Combine(migrations.FullName, "20260101000002_idx_users.sql");
            await File.WriteAllTextAsync(secondPath, """
                -- +migrate NoTransaction
                -- +migrate Up
                create index concurrently idx_users on users(id);
                -- +migrate Down
                drop index concurrently idx_users;
                """, Token).ConfigureAwait(true);
            var thirdPath = Path.Combine(migrations.FullName, "20260101000003_add_col.sql");
            await File.WriteAllTextAsync(thirdPath, """
                -- +migrate Up
                alter table users add column email text;
                -- +migrate Down
                alter table users drop column email;
                """, Token).ConfigureAwait(true);

            var appliedSecond = await runner.MigrateAsync(new MigrationOptions(RequireHistoryTriggers: false), Token).ConfigureAwait(true);
            Assert.Contains("20260101000002_idx_users.sql 2", appliedSecond, StringComparison.Ordinal);
            Assert.Contains("20260101000003_add_col.sql 2", appliedSecond, StringComparison.Ordinal);
            Assert.True(dialect.SessionLockCount >= 1);

            var pretendRollback = await runner.RollbackAsync(new MigrationOptions(Pretend: true, Step: 1), Token).ConfigureAwait(true);
            Assert.Contains("-- [pretend rollback] 20260101000003_add_col.sql", pretendRollback, StringComparison.Ordinal);

            var stepRollback = await runner.RollbackAsync(new MigrationOptions(Step: 1), Token).ConfigureAwait(true);
            Assert.Equal("Rolled back: 20260101000003_add_col.sql", stepRollback);
            Assert.Equal(2, dialect.Applied.Count);

            var batchRollback = await runner.RollbackAsync(cancellationToken: Token).ConfigureAwait(true);
            Assert.Equal("Rolled back: 20260101000002_idx_users.sql", batchRollback);
            Assert.Single(dialect.Applied);

            var refreshed = await runner.RefreshAsync(new MigrationOptions(RequireHistoryTriggers: false), Token).ConfigureAwait(true);
            Assert.Contains("Rolled back: 20260101000001_create_users.sql", refreshed, StringComparison.Ordinal);
            Assert.Contains("20260101000003_add_col.sql 1", refreshed, StringComparison.Ordinal);

            await runner.FreshAsync(new MigrationOptions(RequireHistoryTriggers: false), Token).ConfigureAwait(true);
            Assert.True(dialect.WipedCount >= 1);

            Assert.Equal("Seeded: UsersSeeder", await runner.SeedAsync(new MigrationOptions(SeederClass: "UsersSeeder"), Token).ConfigureAwait(true));
            Assert.Equal("Seeded: DatabaseSeeder", await runner.SeedAsync(cancellationToken: Token).ConfigureAwait(true));
            await Assert.ThrowsAsync<KeyNotFoundException>(() => runner.SeedAsync(new MigrationOptions(SeederClass: "Unknown"), Token)).ConfigureAwait(true);
            Assert.Equal(["users", "default"], seeded);

            var fallbackRunner = new MigrationRunner(db, temp.FullName);
            Assert.Equal("Seeded", await fallbackRunner.SeedAsync(cancellationToken: Token).ConfigureAwait(true));

            var downFile = runner.Create("with_down", includeDown: true);
            var downText = await File.ReadAllTextAsync(Path.Combine(migrations.FullName, downFile), Token).ConfigureAwait(true);
            Assert.Contains("-- +migrate Up", downText, StringComparison.Ordinal);
            Assert.Contains("-- +migrate Down", downText, StringComparison.Ordinal);
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task KeepsTransactionalBatchingAfterHistoricalNoTransactionSupportsPretendRefreshAndLocksRollback()
    {
        var temp = Directory.CreateTempSubdirectory("larasharp-mig-bugs-");
        try
        {
            var migrations = temp.CreateSubdirectory(Path.Combine("migrations", "fake"));
            var dialect = new InMemoryDialect();
            using var source = new FakeDbDataSource("mig");
            var (db, runner) = CreateRunner(source, dialect, temp.FullName);
            await using var dbLifetime = db.ConfigureAwait(true);

            await File.WriteAllTextAsync(Path.Combine(migrations.FullName, "20260101000001_idx.sql"), """
                -- +migrate NoTransaction
                -- +migrate Up
                create index concurrently idx_a on t(id);
                -- +migrate Down
                drop index concurrently idx_a;
                """, Token).ConfigureAwait(true);

            await runner.MigrateAsync(new MigrationOptions(RequireHistoryTriggers: false), Token).ConfigureAwait(true);
            var locksAfterFirst = dialect.SessionLockCount;
            Assert.Equal(1, locksAfterFirst);

            await File.WriteAllTextAsync(Path.Combine(migrations.FullName, "20260101000002_add_col.sql"), """
                -- +migrate Up
                alter table t add column name text;
                -- +migrate Down
                alter table t drop column name;
                """, Token).ConfigureAwait(true);

            // Second migration is transactional; historical NoTransaction must not force session-lock mode.
            await runner.MigrateAsync(new MigrationOptions(RequireHistoryTriggers: false), Token).ConfigureAwait(true);
            Assert.Equal(locksAfterFirst, dialect.SessionLockCount);
            Assert.True(dialect.TransactionLockCount >= 1);

            // Pretend refresh previews both rollback and up SQL without mutating state.
            var pretendRefresh = await runner.RefreshAsync(new MigrationOptions(Pretend: true), Token).ConfigureAwait(true);
            Assert.Contains("-- [pretend rollback] 20260101000002_add_col.sql", pretendRefresh, StringComparison.Ordinal);
            Assert.Contains("-- [pretend] 20260101000001_idx.sql", pretendRefresh, StringComparison.Ordinal);
            Assert.Contains("-- [pretend] 20260101000002_add_col.sql", pretendRefresh, StringComparison.Ordinal);
            Assert.Equal(2, dialect.Applied.Count);

            // Pretend fresh must not wipe the database.
            var wipesBefore = dialect.WipedCount;
            var pretendFresh = await runner.FreshAsync(new MigrationOptions(Pretend: true), Token).ConfigureAwait(true);
            Assert.Equal(wipesBefore, dialect.WipedCount);
            Assert.Contains("-- [pretend] 20260101000002_add_col.sql", pretendFresh, StringComparison.Ordinal);
            Assert.Equal(2, dialect.Applied.Count);

            // Rollback must read applied state only after acquiring the lock (no TOCTOU read before lock).
            dialect.ReadsBeforeLock = 0;
            dialect.InLock = false;
            await runner.RollbackAsync(new MigrationOptions(Step: 1), Token).ConfigureAwait(true);
            Assert.Equal(0, dialect.ReadsBeforeLock);
            Assert.Single(dialect.Applied);

            // PostgresMigrationDialect.WithSessionLockAsync must not mask work failure when unlock fails.
            using var brokenLockSource = new FakeDbDataSource("lock")
            {
                FailureProvider = sql => sql.Contains("pg_advisory_unlock", StringComparison.Ordinal)
                    ? new IOException("unlock failed")
                    : null,
            };
            var lockDriver = new FakeDbDataSource.FakeDriver((_, _) => brokenLockSource);
            var lockConn = new DatabaseConnection("lock", lockDriver, brokenLockSource, ownsSources: false);
            await using var lockConnLifetime = lockConn.ConfigureAwait(true);
            var pgDialect = new PostgresMigrationDialect();
            var workError = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                pgDialect.WithSessionLockAsync(lockConn, _ => throw new InvalidOperationException("original work failure"), Token)).ConfigureAwait(true);
            Assert.Equal("original work failure", workError.Message);
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task RejectsMissingDownSectionsInvalidFilesAndUnsafeProductionFlags()
    {
        var temp = Directory.CreateTempSubdirectory("larasharp-mig-err-");
        try
        {
            var migrations = temp.CreateSubdirectory(Path.Combine("migrations", "fake"));
            var noUpPath = Path.Combine(migrations.FullName, "20260101000001_no_up.sql");
            await File.WriteAllTextAsync(noUpPath, "-- +migrate Down\ndrop table x;", Token).ConfigureAwait(true);
            Assert.Throws<InvalidDataException>(() => MigrationFile.Load(noUpPath));
            File.Delete(noUpPath);

            var badStamp = Path.Combine(migrations.FullName, "not_a_timestamp_test.sql");
            await File.WriteAllTextAsync(badStamp, "select 1;", Token).ConfigureAwait(true);
            Assert.Throws<InvalidDataException>(() => MigrationFile.Load(badStamp));
            File.Delete(badStamp);

            var forwardOnly = Path.Combine(migrations.FullName, "20260101000001_forward_only.sql");
            await File.WriteAllTextAsync(forwardOnly, "create table x(id int);", Token).ConfigureAwait(true);
            var dialect = new InMemoryDialect();
            using var source = new FakeDbDataSource("mig");
            var (db, runner) = CreateRunner(source, dialect, temp.FullName);
            await using var dbLifetime = db.ConfigureAwait(true);

            await runner.MigrateAsync(new MigrationOptions(RequireHistoryTriggers: false), Token).ConfigureAwait(true);
            await Assert.ThrowsAsync<InvalidOperationException>(() => runner.RollbackAsync(cancellationToken: Token)).ConfigureAwait(true);

            await Assert.ThrowsAsync<ArgumentException>(() => PostgresMigrations.RunAsync([], "", "local", temp.FullName, Token)).ConfigureAwait(true);
            await Assert.ThrowsAsync<ArgumentException>(() => PostgresMigrations.RunAsync(["migrate", "--bogus"], "", "local", temp.FullName, Token)).ConfigureAwait(true);
            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => PostgresMigrations.RunAsync(["migrate:rollback", "--step=0"], "", "local", temp.FullName, Token)).ConfigureAwait(true);
            await Assert.ThrowsAsync<InvalidOperationException>(() => PostgresMigrations.RunAsync(["db:wipe"], "", "production", temp.FullName, Token)).ConfigureAwait(true);
            await Assert.ThrowsAsync<InvalidOperationException>(() => PostgresMigrations.RunAsync(["migrate:rollback"], "", "production", temp.FullName, Token)).ConfigureAwait(true);
            await Assert.ThrowsAsync<InvalidOperationException>(() => PostgresMigrations.RunAsync(["migrate:reset"], "", "production", temp.FullName, Token)).ConfigureAwait(true);
            await Assert.ThrowsAsync<InvalidOperationException>(() => PostgresMigrations.RunAsync(["migrate:refresh"], "", "production", temp.FullName, Token)).ConfigureAwait(true);
            var created = await PostgresMigrations.RunAsync(["make:migration", "add_notes", "--down"], "", "local", temp.FullName, Token).ConfigureAwait(true);
            Assert.EndsWith("_add_notes.sql", created, StringComparison.Ordinal);

            using var fixture = new Fixture();
            await File.AppendAllTextAsync(fixture.PathName, """

                DB_HOST=localhost
                DB_PORT=5432
                DB_DATABASE=app
                DB_USERNAME=app
                DB_PASSWORD=secret
                DB_REQUIRE_HISTORY_TRIGGERS=false
                """, Token).ConfigureAwait(true);
            Assert.False(ApplicationOptions.Load(fixture.PathName).Settings.Get<DatabaseOptions>().RequireHistoryTriggers);
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task EnforcesProhibitDestructiveInRunnerAndThroughDatabaseManagerEvenWithForce()
    {
        var temp = Directory.CreateTempSubdirectory("larasharp-mig-prohibit-");
        try
        {
            var migrations = temp.CreateSubdirectory(Path.Combine("migrations", "fake"));
            await File.WriteAllTextAsync(Path.Combine(migrations.FullName, "20260101000001_init.sql"), """
                -- +migrate Up
                create table t(id int primary key);
                -- +migrate Down
                drop table t;
                """, Token).ConfigureAwait(true);

            var dialect = new InMemoryDialect();
            using var source = new FakeDbDataSource("mig");
            var driver = new FakeDbDataSource.FakeDriver((_, _) => source, dialect);
            var manager = new DatabaseManager(
                new Dictionary<string, IDatabaseDriver>(StringComparer.Ordinal) { ["fake"] = driver },
                new FakeConnectionOptions("default"),
                temp.FullName);
            await using var managerLifetime = manager.ConfigureAwait(true);

            var db = manager.Connection();
            var runner = new MigrationRunner(db, temp.FullName);
            var prohibitOptions = new MigrationOptions(Force: true, ProhibitDestructive: true);

            await Assert.ThrowsAsync<InvalidOperationException>(() => runner.FreshAsync(prohibitOptions, Token)).ConfigureAwait(true);
            await Assert.ThrowsAsync<InvalidOperationException>(() => runner.RefreshAsync(prohibitOptions, Token)).ConfigureAwait(true);
            await Assert.ThrowsAsync<InvalidOperationException>(() => runner.ResetAsync(prohibitOptions, Token)).ConfigureAwait(true);
            await Assert.ThrowsAsync<InvalidOperationException>(() => runner.WipeAsync(prohibitOptions, Token)).ConfigureAwait(true);
            Assert.Equal(0, dialect.WipedCount);

            manager.ProhibitDestructiveCommands();
            await Assert.ThrowsAsync<InvalidOperationException>(() => runner.FreshAsync(new MigrationOptions(Force: true), Token)).ConfigureAwait(true);
            await Assert.ThrowsAsync<InvalidOperationException>(() => runner.RefreshAsync(new MigrationOptions(Force: true), Token)).ConfigureAwait(true);
            await Assert.ThrowsAsync<InvalidOperationException>(() => runner.ResetAsync(new MigrationOptions(Force: true), Token)).ConfigureAwait(true);
            await Assert.ThrowsAsync<InvalidOperationException>(() => runner.WipeAsync(Token)).ConfigureAwait(true);

            foreach (var command in new[] { "migrate:fresh", "migrate:refresh", "migrate:reset", "db:wipe" })
            {
                await Assert.ThrowsAsync<InvalidOperationException>(() =>
                    MigrationCommand.RunAsync([command, "--force"], manager, "local", temp.FullName, cancellationToken: Token)).ConfigureAwait(true);
            }

            // Non-destructive commands still succeed via manager even when destructive commands are prohibited.
            Assert.Contains("pending", await MigrationCommand.RunAsync(["migrate:status"], manager, "local", temp.FullName, cancellationToken: Token).ConfigureAwait(true), StringComparison.Ordinal);
            Assert.EndsWith("_note.sql", await MigrationCommand.RunAsync(["make:migration", "note"], manager, "local", temp.FullName, cancellationToken: Token).ConfigureAwait(true), StringComparison.Ordinal);
            await Assert.ThrowsAsync<ArgumentException>(() => MigrationCommand.RunAsync([], manager, "local", temp.FullName, cancellationToken: Token)).ConfigureAwait(true);

            manager.ProhibitDestructiveCommands(false);
            Assert.Equal("Wiped", await MigrationCommand.RunAsync(["db:wipe"], manager, "local", temp.FullName, cancellationToken: Token).ConfigureAwait(true));
        }
        finally
        {
            temp.Delete(recursive: true);
        }
    }

    private static (DatabaseConnection Connection, MigrationRunner Runner) CreateRunner(
        FakeDbDataSource source,
        InMemoryDialect dialect,
        string directory,
        IReadOnlyDictionary<string, ISeeder>? seeders = null)
    {
        var driver = new FakeDbDataSource.FakeDriver((_, _) => source, dialect);
        var db = new DatabaseConnection("mig", driver, source, directory: directory, ownsSources: false);
        return (db, new MigrationRunner(db, directory, seeders));
    }

    private sealed class RecordingSeeder(string name, List<string> log) : ISeeder
    {
        public Task SeedAsync(IDatabaseConnection connection, CancellationToken cancellationToken = default)
        {
            log.Add(name);
            return Task.CompletedTask;
        }
    }

    private sealed class InMemoryDialect : IDatabaseMigrationDialect
    {
        public List<AppliedMigration> Applied { get; } = [];
        public bool Initialized { get; private set; }
        public int SessionLockCount { get; private set; }
        public int TransactionLockCount { get; private set; }
        public int WipedCount { get; private set; }
        public bool InLock { get; set; }
        public int ReadsBeforeLock { get; set; }

        public Task AcquireTransactionLockAsync(IDatabaseConnection connection, CancellationToken cancellationToken = default)
        {
            TransactionLockCount++;
            InLock = true;
            return Task.CompletedTask;
        }

        public async Task WithSessionLockAsync(IDatabaseConnection connection, Func<CancellationToken, Task> work, CancellationToken cancellationToken = default)
        {
            SessionLockCount++;
            InLock = true;
            try
            {
                await work(cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                InLock = false;
            }
        }

        public Task<bool> IsInitializedAsync(IDatabaseConnection connection, CancellationToken cancellationToken = default) => Task.FromResult(Initialized);

        public Task BootstrapAsync(IDatabaseConnection connection, CancellationToken cancellationToken = default)
        {
            Initialized = true;
            return Task.CompletedTask;
        }

        public Task<IReadOnlyList<AppliedMigration>> ReadAppliedAsync(IDatabaseConnection connection, int limit, CancellationToken cancellationToken = default)
        {
            if (!InLock)
                ReadsBeforeLock++;
            return Task.FromResult<IReadOnlyList<AppliedMigration>>(Applied.OrderBy(item => item.Name, StringComparer.Ordinal).Take(limit).ToArray());
        }

        public Task RecordAsync(IDatabaseConnection connection, AppliedMigration migration, CancellationToken cancellationToken = default)
        {
            Applied.Add(migration);
            return Task.CompletedTask;
        }

        public Task RemoveAsync(IDatabaseConnection connection, string name, CancellationToken cancellationToken = default)
        {
            Applied.RemoveAll(item => item.Name == name);
            return Task.CompletedTask;
        }

        public Task WipeAsync(IDatabaseConnection connection, CancellationToken cancellationToken = default)
        {
            WipedCount++;
            Initialized = false;
            Applied.Clear();
            return Task.CompletedTask;
        }

        public Task VerifyAfterMigrateAsync(IDatabaseConnection connection, bool requireHistoryTriggers, CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
