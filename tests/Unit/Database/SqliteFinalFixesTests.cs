using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Bootstrap.Console.Commands.Database;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Database.Migrations;
using Larasharp.Framework.Validation.Contracts;
using Larasharp.Tests.Support.Core;
using Microsoft.Data.Sqlite;
using System.Buffers.Binary;
using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using Xunit;

namespace Larasharp.Tests.Unit.Database;

public sealed class SqliteFinalFixesTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private enum BigUnsignedEnum : ulong
    {
        Safe = long.MaxValue,
        TooLarge = (ulong)long.MaxValue + 1UL,
    }

    [Fact]
    public async Task ClrDoublesAndFloatsMatchStoredValuesAcrossTextRealNumericAndUntypedColumns()
    {
        using var workspace = new TempWorkspace();
        var db = SqliteTestFixture.OpenFileDb(Path.Combine(workspace.Root, "doubles.sqlite"));
        await using var lifetime = db.ConfigureAwait(false);
        string[] columns = ["v_text", "v_real", "v_num", "v_any"];

        await db.ExecuteAsync(SqlQuery.Raw("""
            CREATE TABLE double_probe (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                v_text TEXT,
                v_real REAL,
                v_num NUMERIC,
                v_blob BLOB,
                v_any
            );
            CREATE INDEX idx_dp_text ON double_probe(v_text);
            CREATE INDEX idx_dp_real ON double_probe(v_real);
            CREATE INDEX idx_dp_num ON double_probe(v_num);
            CREATE INDEX idx_dp_any ON double_probe(v_any);
            """), Token);

        var checker = new DatabaseRuleChecker(db);
        object[] namedValues =
        [
            19.99d, 0.1d, 4.35d, 1e20d, 1.5e-7d,
            -19.99d, -0.1d, -4.35d, -1e20d, -1.5e-7d,
            0d, 5.0d, 1e16d,
            19.99f, 0.1f, 4.35f, -19.99f, 1.5e-7f, 1e20f,
        ];

        foreach (var value in namedValues)
        {
            await db.ExecuteAsync(SqlQuery.Raw("DELETE FROM double_probe;"), Token);
            await db.ExecuteAsync($"""
                INSERT INTO double_probe (v_text, v_real, v_num, v_blob, v_any)
                VALUES ({value}, {value}, {value}, {value}, {value})
                """, Token);

            foreach (var col in columns)
            {
                Assert.True(
                    await checker.ExistsAsync(new DatabaseRuleQuery("double_probe", col, value), Token),
                    $"exists failed for {value} ({value.GetType().Name}) in {col}");
                Assert.True(
                    await checker.ExistsAsync(new DatabaseRuleQuery("double_probe", col, value) { IsUnique = true }, Token),
                    $"unique failed for {value} ({value.GetType().Name}) in {col}");
                Assert.False(
                    await checker.ExistsAsync(new DatabaseRuleQuery("double_probe", col, value, IgnoreValue: value, IgnoreColumn: col), Token),
                    $"ignore failed for {value} ({value.GetType().Name}) in {col}");
            }

            Assert.True(
                await checker.ExistsAsync(new DatabaseRuleQuery("double_probe", "v_blob", value), Token),
                $"exists failed for {value} ({value.GetType().Name}) in v_blob");
        }

        // Externally stored text in BLOB and untyped columns matches CLR double via canonical "R" text.
        await db.ExecuteAsync(SqlQuery.Raw("DELETE FROM double_probe;"), Token);
        await db.ExecuteAsync($"INSERT INTO double_probe (v_text, v_blob, v_any) VALUES ({"19.99"}, {"19.99"}, {"19.99"})", Token);
        Assert.True(await checker.ExistsAsync(new DatabaseRuleQuery("double_probe", "v_blob", 19.99d), Token));
        Assert.True(await checker.ExistsAsync(new DatabaseRuleQuery("double_probe", "v_any", 19.99d), Token));

        // EXPLAIN QUERY PLAN must still use index seek for doubles on TEXT columns.
        foreach (var probe in new[] { 19.99d, 1e20d })
        {
            var built = DatabaseRuleChecker.BuildQuery(new DatabaseRuleQuery("double_probe", "v_text", probe), "sqlite");
            var plan = await db.QueryAsync(SqlQuery.From($"EXPLAIN QUERY PLAN {built}"), static r => r.GetString(3), Token);
            Assert.Contains(plan, static line => line.Contains("SEARCH double_probe USING", StringComparison.Ordinal));
            Assert.DoesNotContain(plan, static line => line.Contains("SCAN double_probe", StringComparison.Ordinal));
        }

        // 500 random two-decimal + 500 arbitrary doubles stored through the driver.
        await AssertRandomDoublesRoundTripAsync(db, checker, columns);
    }

    private static async Task AssertRandomDoublesRoundTripAsync(
        DatabaseConnection db,
        DatabaseRuleChecker checker,
        string[] columns)
    {
        var values = new HashSet<double>(1000);
        while (values.Count < 500)
            values.Add(RandomNumberGenerator.GetInt32(-10_000_000, 10_000_001) / 100.0);
        Span<byte> buf = stackalloc byte[8];
        while (values.Count < 1000)
        {
            RandomNumberGenerator.Fill(buf);
            var bits = BinaryPrimitives.ReadUInt64LittleEndian(buf);
            var sign = (bits & 1UL) == 0 ? 1.0 : -1.0;
            var fraction = ((bits >> 1) & ((1UL << 53) - 1)) / (double)(1UL << 53);
            var mantissa = 1.0 + (fraction * 8.999999999999);
            var exponent = RandomNumberGenerator.GetInt32(-30, 31);
            var candidate = sign * mantissa * Math.Pow(10.0, exponent);
            if (double.IsFinite(candidate))
                values.Add(candidate);
        }

        await db.ExecuteAsync(SqlQuery.Raw("DELETE FROM double_probe;"), Token).ConfigureAwait(false);
        await db.TransactionAsync(async _ =>
        {
            foreach (var v in values)
            {
                await db.ExecuteAsync($"""
                    INSERT INTO double_probe (v_text, v_real, v_num, v_any)
                    VALUES ({v}, {v}, {v}, {v})
                    """, Token).ConfigureAwait(false);
            }
        }, cancellationToken: Token).ConfigureAwait(false);

        foreach (var v in values)
        {
            foreach (var col in columns)
            {
                Assert.True(
                    await checker.ExistsAsync(new DatabaseRuleQuery("double_probe", col, v), Token).ConfigureAwait(false),
                    $"Random double exists failed for {v:R} in {col}");
                Assert.True(
                    await checker.ExistsAsync(new DatabaseRuleQuery("double_probe", col, v) { IsUnique = true }, Token).ConfigureAwait(false),
                    $"Random double unique failed for {v:R} in {col}");
                Assert.False(
                    await checker.ExistsAsync(new DatabaseRuleQuery("double_probe", col, v, IgnoreValue: v, IgnoreColumn: col), Token).ConfigureAwait(false),
                    $"Random double ignore failed for {v:R} in {col}");
            }
        }
    }

    [Fact]
    public void PragmaGuardAllowsTriggerWithUnquotedEndColumnAndRejectsTrailingCommitAndBom()
    {
        (string Sql, string? Expected)[] cases =
        [
            ("CREATE TRIGGER tr_range BEFORE INSERT ON intervals BEGIN SELECT RAISE(ABORT, 'x') WHERE new.end < new.start; END;", null),
            ("CREATE TRIGGER tr_log AFTER INSERT ON intervals BEGIN INSERT INTO l(start,end) VALUES (new.start, new.end); END;", null),
            ("CREATE TRIGGER tr_alias AFTER INSERT ON intervals BEGIN SELECT 1 AS end; END;", null),
            ("CREATE TRIGGER tr_nested_case AFTER INSERT ON intervals BEGIN SELECT CASE WHEN new.end > 0 THEN CASE WHEN new.start > 0 THEN 1 ELSE 0 END ELSE -1 END; END;", null),
            ("CREATE TRIGGER tr_trailing_commit BEFORE INSERT ON intervals BEGIN SELECT RAISE(ABORT, 'x') WHERE new.end < new.start; /* c */ -- c\n END; COMMIT;", "COMMIT"),
            ("CREATE TRIGGER tr_case_then_commit AFTER INSERT ON intervals BEGIN SELECT CASE WHEN 1 THEN CASE WHEN 2 THEN 2 END END; END; COMMIT;", "COMMIT"),
            ("\uFEFFCOMMIT;", "COMMIT"),
            ("SELECT 1;\uFEFFROLLBACK;", "ROLLBACK"),
        ];

        foreach (var (sql, expected) in cases)
            Assert.Equal(expected, SqlitePragmaGuard.FindTopLevelTransactionStatement(sql));

        Assert.True(SqlitePragmaGuard.SetsForeignKeys("\uFEFFPRAGMA foreign_keys = OFF;"));
    }

    [Fact]
    public void RedactPathsTreatsDoubledApostropheAsPartOfQuotedPath()
    {
        (string Message, string Expected)[] exactCases =
        [
            ("SQLite Error 1: '/Users/O''Brien/my dir/d.db'.", "Database command failed: SQLite Error 1: '<path>'."),
            (@"SQLite Error 1: 'C:\Users\O''Brien\My App\d.db'.", "Database command failed: SQLite Error 1: '<path>'."),
        ];

        foreach (var (message, expected) in exactCases)
            Assert.Equal(expected, DatabaseCommand.Describe(new SqliteException(message, 1)));

        var describedCheck = DatabaseCommand.Describe(
            new SqliteException("SQLite Error 19: 'CHECK constraint failed: path LIKE ''/api/v1/%'' AND id > 0'.", 19));
        Assert.NotNull(describedCheck);
        Assert.DoesNotContain("/api/v1", describedCheck, StringComparison.Ordinal);
        Assert.Contains("AND id > 0", describedCheck, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FractionalDecimalNeverMatchesIntegerCellAndLargeIntegersMatchInRealColumn()
    {
        using var workspace = new TempWorkspace();
        var db = SqliteTestFixture.OpenFileDb(Path.Combine(workspace.Root, "numeric_cells.sqlite"));
        await using var lifetime = db.ConfigureAwait(false);

        await db.ExecuteAsync(SqlQuery.Raw("""
            CREATE TABLE big_nums (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                col_int INTEGER NOT NULL,
                col_real REAL NOT NULL
            );
            CREATE INDEX idx_big_int ON big_nums(col_int);
            CREATE INDEX idx_big_real ON big_nums(col_real);
            """), Token);

        const long above53 = 9_007_199_254_740_993L; // 2^53 + 1
        const long roundedTarget = 9_007_199_254_740_994L;
        await db.ExecuteAsync($"INSERT INTO big_nums (col_int, col_real) VALUES ({roundedTarget}, {above53})", Token);

        var checker = new DatabaseRuleChecker(db);
        (string Column, object Value, bool Unique, bool Expected)[] probes =
        [
            ("col_int", "9007199254740993.5", false, false),
            ("col_int", "9007199254740993.5", true, false),
            ("col_int", 9007199254740993.5m, false, false),
            ("col_int", "9007199254740994.0", false, true),
            ("col_int", 9007199254740994.0m, false, true),
            ("col_real", above53, false, true),
            ("col_real", above53.ToString(CultureInfo.InvariantCulture), false, true),
            ("col_real", (decimal)above53, false, true),
            ("col_int", above53, false, false),
            ("col_int", roundedTarget, false, true),
        ];

        foreach (var (column, value, unique, expected) in probes)
        {
            var actual = await checker.ExistsAsync(new DatabaseRuleQuery("big_nums", column, value) { IsUnique = unique }, Token);
            Assert.Equal(expected, actual);
        }
    }

    [Fact]
    public async Task MigrationLockResolvesSymlinkedDatabaseToSameLockAndHeldKey()
    {
        using var workspace = new TempWorkspace();
        var realDir = Path.Combine(workspace.Root, "real");
        var linkDir = Path.Combine(workspace.Root, "link_dir");
        Directory.CreateDirectory(realDir);
        var realPath = Path.Combine(realDir, "app.sqlite");
        var fileLinkPath = Path.Combine(workspace.Root, "alias.sqlite");

        var driver = new SqliteDatabaseDriver();
        var realSource = (SqliteDataSource)driver.CreateDataSource(SqliteTestFixture.CreateOptions(realPath, "real"));
        realSource.EnsureDatabaseFileExists();
        File.CreateSymbolicLink(fileLinkPath, realPath);
        Directory.CreateSymbolicLink(linkDir, realDir);
        var dirLinkDbPath = Path.Combine(linkDir, "app.sqlite");

        var fileLinkSource = (SqliteDataSource)driver.CreateDataSource(SqliteTestFixture.CreateOptions(fileLinkPath, "file-link"));
        var dirLinkSource = (SqliteDataSource)driver.CreateDataSource(SqliteTestFixture.CreateOptions(dirLinkDbPath, "dir-link"));
        await using var life1 = realSource.ConfigureAwait(false);
        await using var life2 = fileLinkSource.ConfigureAwait(false);
        await using var life3 = dirLinkSource.ConfigureAwait(false);

        var sw = Stopwatch.GetTimestamp();
        await SqliteMigrationLock.RunWithLockAsync(realSource, async ct =>
        {
            Assert.True(SqliteMigrationLock.IsHeldByCurrentFlow(fileLinkSource));
            Assert.True(SqliteMigrationLock.IsHeldByCurrentFlow(dirLinkSource));

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                SqliteMigrationLock.RunWithLockAsync(fileLinkSource, _ => Task.FromResult(0), ct)).ConfigureAwait(false);
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                SqliteMigrationLock.RunWithLockAsync(dirLinkSource, _ => Task.FromResult(0), ct)).ConfigureAwait(false);
            return 0;
        }, Token);
        Assert.True(Stopwatch.GetElapsedTime(sw) < TimeSpan.FromSeconds(15));
    }

    [Fact]
    public async Task WithoutForeignKeysDistinguishesReplacedViolationInSameTableAndHandlesWithoutRowId()
    {
        using var workspace = new TempWorkspace();
        var (dbDir, migrationsDir, connOptions, driver) = await SqliteTestFixture.InitAndMigrateAsync(workspace, "fk_diff.sqlite", """
            -- +migrate Up
            CREATE TABLE owners (id INTEGER PRIMARY KEY);
            CREATE TABLE tasks (id INTEGER PRIMARY KEY, owner_id INTEGER NOT NULL REFERENCES owners(id));
            CREATE TABLE wr_tasks (id INTEGER PRIMARY KEY, owner_id INTEGER NOT NULL REFERENCES owners(id)) WITHOUT ROWID;
            INSERT INTO owners (id) VALUES (1);
            INSERT INTO tasks (id, owner_id) VALUES (20, 1);
            INSERT INTO wr_tasks (id, owner_id) VALUES (2, 1);
            -- +migrate Down
            DROP TABLE wr_tasks;
            DROP TABLE tasks;
            DROP TABLE owners;
            """, Token);

        var db = new DatabaseConnection("seed", driver, driver.CreateDataSource(connOptions));
        await using (db.ConfigureAwait(false))
        {
            await db.ExecuteAsync(SqlQuery.Raw("""
                PRAGMA foreign_keys = OFF;
                INSERT INTO tasks (id, owner_id) VALUES (10, 999);
                INSERT INTO wr_tasks (id, owner_id) VALUES (1, 999);
                """), Token);
        }

        // Remove pre-existing violation (row 10 in tasks) and add a new violation (row 20 in tasks, row 2 in wr_tasks).
        await SqliteTestFixture.WriteMigrationAsync(migrationsDir, "20260101000001_swap_violation.sql", """
            -- +migrate WithoutForeignKeys
            -- +migrate Up
            DELETE FROM tasks WHERE id = 10;
            DELETE FROM owners WHERE id = 1;
            """, Token);

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            SqliteTestFixture.RunCmdAsync(["migrate"], connOptions, driver, dbDir, Token));
        Assert.Contains("1 pre-existing, 2 new", error.Message, StringComparison.Ordinal);
        Assert.Contains("existing: wr_tasks (1)", error.Message, StringComparison.Ordinal);
        Assert.Contains("new: tasks (1), wr_tasks (1)", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task BindingUInt64AboveInt64MaxThrowsOverflowAcrossEveryParameterPath()
    {
        var driver = new SqliteDatabaseDriver();
        var param = new SqliteParameter();
        object[] overflowInputs =
        [
            ulong.MaxValue,
            (ulong)long.MaxValue + 1UL,
            new SqlParameter(ulong.MaxValue, DbType.UInt64),
            BigUnsignedEnum.TooLarge,
        ];
        foreach (var bad in overflowInputs)
            Assert.Throws<OverflowException>(() => driver.BindParameter(param, 0, bad));

        using var workspace = new TempWorkspace();
        var dbDir = Path.Combine(workspace.Root, "database");
        var queryDir = Path.Combine(dbDir, "queries", "sqlite");
        Directory.CreateDirectory(queryDir);
        await File.WriteAllTextAsync(Path.Combine(queryDir, "insert_u64.sql"), "INSERT INTO u64_vals (v) VALUES (@v);", Token);
        await File.WriteAllTextAsync(Path.Combine(queryDir, "scalar_u64.sql"), "SELECT @v;", Token);

        var db = SqliteTestFixture.OpenFileDb(Path.Combine(workspace.Root, "u64.sqlite"), directory: dbDir);
        await using var lifetime = db.ConfigureAwait(false);
        await db.ExecuteAsync(SqlQuery.Raw("CREATE TABLE u64_vals (id INTEGER PRIMARY KEY AUTOINCREMENT, v INTEGER NOT NULL);"), Token);

        // Values up to long.MaxValue work as before.
        await db.ExecuteAsync($"INSERT INTO u64_vals (v) VALUES ({0UL}), ({42UL}), ({(ulong)long.MaxValue})", Token);
        var stored = await db.QueryAsync(SqlQuery.Raw("SELECT v FROM u64_vals ORDER BY id"), static r => r.GetInt64(0), Token);
        Assert.Equal([0L, 42L, long.MaxValue], stored);
        Assert.Equal(long.MaxValue, await db.ScalarAsync<long>($"SELECT {BigUnsignedEnum.Safe}", Token));

        await Assert.ThrowsAsync<OverflowException>(() =>
            db.ExecuteAsync($"INSERT INTO u64_vals (v) VALUES ({ulong.MaxValue})", Token));
        await Assert.ThrowsAsync<OverflowException>(() =>
            db.ScalarAsync<long>($"SELECT {ulong.MaxValue}", Token));
        await Assert.ThrowsAsync<OverflowException>(() =>
            db.ExecuteFileAsync("insert_u64", [("v", ulong.MaxValue)], Token));
        await Assert.ThrowsAsync<OverflowException>(() =>
            db.ScalarFileAsync<long>("scalar_u64", [("v", ulong.MaxValue)], Token));
        await Assert.ThrowsAsync<OverflowException>(() =>
            db.ExecuteBatchAsync([SqlQuery.From($"INSERT INTO u64_vals (v) VALUES ({ulong.MaxValue})")], Token));
        await Assert.ThrowsAsync<OverflowException>(() =>
            db.QueryMultipleAsync([SqlQuery.From($"SELECT {ulong.MaxValue}")], static (g, ct) => g.ReadScalarAsync<long>(ct), Token));
    }

    [Fact]
    public async Task NonIsoTimestampsCompareAsExactTextAndZeroOffsetFractionalMatchesZForm()
    {
        using var workspace = new TempWorkspace();
        var db = SqliteTestFixture.OpenFileDb(Path.Combine(workspace.Root, "timestamps.sqlite"));
        await using var lifetime = db.ConfigureAwait(false);

        await db.ExecuteAsync(SqlQuery.Raw("""
            CREATE TABLE events (
                id INTEGER PRIMARY KEY,
                ts TEXT NOT NULL
            );
            CREATE INDEX idx_events_ts ON events(ts);
            """), Token);

        await db.ExecuteAsync($"""
            INSERT INTO events (id, ts) VALUES
                ({1}, {"2026-01-02 03:04:05 GMT"}),
                ({2}, {"2026-01-02T03:04:05.0000000+00:00"})
            """, Token);

        var checker = new DatabaseRuleChecker(db);

        // Non-ISO timestamp compares as exact text only, never converted to machine timezone.
        Assert.True(await checker.ExistsAsync(new DatabaseRuleQuery("events", "ts", "2026-01-02 03:04:05 GMT"), Token));
        Assert.False(await checker.ExistsAsync(new DatabaseRuleQuery("events", "ts", "2026-01-02 03:04:05 GMT", Clauses:
        [
            new DatabaseRuleClause(DatabaseRuleClauseKind.Equals, "id", 2),
        ]), Token));
        var localEquivalent = new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero).ToLocalTime().ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture);
        if (!string.Equals(localEquivalent, "2026-01-02T03:04:05", StringComparison.Ordinal))
        {
            await db.ExecuteAsync($"INSERT INTO events (id, ts) VALUES ({3}, {localEquivalent})", Token);
            Assert.False(await checker.ExistsAsync(new DatabaseRuleQuery("events", "ts", "2026-01-02 03:04:05 GMT", Clauses:
            [
                new DatabaseRuleClause(DatabaseRuleClauseKind.Equals, "id", 3),
            ]), Token));
        }

        // Externally stored '...05.0000000+00:00' matches the same instant in Z form and uses index seek.
        Assert.True(await checker.ExistsAsync(new DatabaseRuleQuery("events", "ts", "2026-01-02T03:04:05Z"), Token));
        Assert.True(await checker.ExistsAsync(new DatabaseRuleQuery("events", "ts", new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero)), Token));
        var built = DatabaseRuleChecker.BuildQuery(new DatabaseRuleQuery("events", "ts", "2026-01-02T03:04:05Z"), "sqlite");
        var plan = await db.QueryAsync(SqlQuery.From($"EXPLAIN QUERY PLAN {built}"), static r => r.GetString(3), Token);
        Assert.Contains(plan, static line => line.Contains("SEARCH events USING", StringComparison.Ordinal));
        Assert.DoesNotContain(plan, static line => line.Contains("SCAN events", StringComparison.Ordinal));
    }
}
