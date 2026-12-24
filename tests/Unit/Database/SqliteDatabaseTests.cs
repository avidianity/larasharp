using System.Collections.Concurrent;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Tests.Support.Core;
using Microsoft.Data.Sqlite;
using System.Data;
using System.Data.Common;
using System.Diagnostics;
using Xunit;

namespace Larasharp.Tests.Unit.Database;

public sealed partial class SqliteDatabaseTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private enum SampleStatus
    {
        Draft = 0,
        Active = 1,
        Archived = 2,
    }

    [SqlRow]
    private sealed partial record AllTypesRow(
        Guid Id,
        DateTimeOffset CreatedAt,
        DateTime LocalStamp,
        DateOnly BirthDate,
        TimeOnly AlarmTime,
        decimal Amount,
        bool IsActive,
        byte[] Payload,
        SampleStatus Status,
        string? Note);

    [Fact]
    public async Task RoundTripsAllTypesParametersStreamingMultiResultAndBatchesOnMemoryAndFile()
    {
        using var workspace = new TempWorkspace();
        var filePath = Path.Combine(workspace.Root, "app.sqlite");
        var memory = CreateMemoryConnection();
        await using (memory.ConfigureAwait(false))
            await RunFullSemanticsAsync(memory, Token);
        var file = CreateFileConnection(filePath, createFile: true);
        await using (file.ConfigureAwait(false))
            await RunFullSemanticsAsync(file, Token);
    }

    private static async Task RunFullSemanticsAsync(IDatabaseConnection db, CancellationToken ct)
    {
        await db.ExecuteAsync(SqlQuery.Raw("""
            CREATE TABLE items (
                id TEXT PRIMARY KEY,
                created_at TEXT NOT NULL,
                local_stamp TEXT NOT NULL,
                birth_date TEXT NOT NULL,
                alarm_time TEXT NOT NULL,
                amount TEXT NOT NULL,
                is_active INTEGER NOT NULL,
                payload BLOB NOT NULL,
                status INTEGER NOT NULL,
                note TEXT
            );
            """), ct).ConfigureAwait(false);

        var expected = new AllTypesRow(
            Guid.NewGuid(),
            new DateTimeOffset(2026, 5, 10, 14, 30, 45, TimeSpan.FromHours(8)),
            new DateTime(2026, 5, 10, 14, 30, 45, DateTimeKind.Unspecified),
            new DateOnly(1999, 12, 31),
            new TimeOnly(7, 15, 30),
            12345.67m,
            true,
            [1, 2, 3, 255],
            SampleStatus.Active,
            "hello");

        var inserted = await db.ExecuteAsync($"""
            INSERT INTO items (id, created_at, local_stamp, birth_date, alarm_time, amount, is_active, payload, status, note)
            VALUES ({expected.Id}, {expected.CreatedAt}, {expected.LocalStamp}, {expected.BirthDate}, {expected.AlarmTime},
                    {expected.Amount}, {expected.IsActive}, {expected.Payload}, {expected.Status}, {expected.Note})
            """, ct).ConfigureAwait(false);
        Assert.Equal(1, inserted);

        var secondId = Guid.NewGuid();
        var batchCounts = await db.ExecuteBatchAsync([
            SqlQuery.From($"""
                INSERT INTO items (id, created_at, local_stamp, birth_date, alarm_time, amount, is_active, payload, status, note)
                VALUES ({secondId}, {expected.CreatedAt}, {expected.LocalStamp}, {expected.BirthDate}, {expected.AlarmTime},
                        {99.5m}, {false}, {new byte[] { 9 }}, {SampleStatus.Archived}, {(string?)null})
                """),
            SqlQuery.From($"UPDATE items SET note = {"updated"} WHERE id = {secondId}"),
        ], ct).ConfigureAwait(false);
        Assert.Equal([1, 1], batchCounts);

        var row = await db.QuerySingleAsync<AllTypesRow>(SqlQuery.From($"SELECT * FROM items WHERE id = {expected.Id}"), ct).ConfigureAwait(false);
        Assert.Equal(expected.Id, row.Id);
        Assert.Equal(expected.CreatedAt, row.CreatedAt);
        Assert.Equal(expected.LocalStamp, row.LocalStamp);
        Assert.Equal(expected.BirthDate, row.BirthDate);
        Assert.Equal(expected.AlarmTime, row.AlarmTime);
        Assert.Equal(expected.Amount, row.Amount);
        Assert.Equal(expected.IsActive, row.IsActive);
        Assert.Equal(expected.Payload, row.Payload);
        Assert.Equal(expected.Status, row.Status);
        Assert.Equal(expected.Note, row.Note);

        Assert.True(await db.ExistsAsync($"SELECT 1 FROM items WHERE id = {expected.Id}", ct).ConfigureAwait(false));
        Assert.Equal(2, await db.ScalarAsync<int>(SqlQuery.Raw("SELECT COUNT(*) FROM items"), ct).ConfigureAwait(false));
        Assert.Equal(2L, await db.ScalarAsync<long>(SqlQuery.Raw("SELECT COUNT(*) FROM items"), ct).ConfigureAwait(false));
        Assert.Equal((short)2, await db.ScalarAsync<short>(SqlQuery.Raw("SELECT COUNT(*) FROM items"), ct).ConfigureAwait(false));
        Assert.Equal((byte)2, await db.ScalarAsync<byte>(SqlQuery.Raw("SELECT COUNT(*) FROM items"), ct).ConfigureAwait(false));
        Assert.True(await db.ScalarAsync<bool>(SqlQuery.Raw("SELECT EXISTS (SELECT 1 FROM items)"), ct).ConfigureAwait(false));
        Assert.Equal(expected.Id, await db.ScalarAsync<Guid>($"SELECT id FROM items WHERE id = {expected.Id}", ct).ConfigureAwait(false));
        Assert.Equal(expected.CreatedAt, await db.ScalarAsync<DateTimeOffset>($"SELECT created_at FROM items WHERE id = {expected.Id}", ct).ConfigureAwait(false));
        Assert.Equal(expected.LocalStamp, await db.ScalarAsync<DateTime>($"SELECT local_stamp FROM items WHERE id = {expected.Id}", ct).ConfigureAwait(false));
        Assert.Equal(expected.BirthDate, await db.ScalarAsync<DateOnly>($"SELECT birth_date FROM items WHERE id = {expected.Id}", ct).ConfigureAwait(false));
        Assert.Equal(expected.AlarmTime, await db.ScalarAsync<TimeOnly>($"SELECT alarm_time FROM items WHERE id = {expected.Id}", ct).ConfigureAwait(false));
        Assert.Equal(expected.Amount, await db.ScalarAsync<decimal>($"SELECT amount FROM items WHERE id = {expected.Id}", ct).ConfigureAwait(false));
        Assert.Equal(1.5d, await db.ScalarAsync<double>(SqlQuery.Raw("SELECT 1.5"), ct).ConfigureAwait(false));
        Assert.Equal(1.5f, await db.ScalarAsync<float>(SqlQuery.Raw("SELECT 1.5"), ct).ConfigureAwait(false));
        Assert.Null(await db.ScalarAsync<int?>(SqlQuery.Raw("SELECT NULL"), ct).ConfigureAwait(false));

        var streamed = new List<Guid>();
        await foreach (var id in db.StreamAsync(SqlQuery.Raw("SELECT id FROM items ORDER BY is_active DESC"), static r => r.GetFieldValue<Guid>(0), ct).ConfigureAwait(false))
            streamed.Add(id);
        Assert.Equal([expected.Id, secondId], streamed);

        var multiSingle = await db.QueryMultipleAsync(
            SqlQuery.Raw("SELECT COUNT(*) FROM items; SELECT is_active FROM items ORDER BY is_active DESC;"),
            ReadCountAndFlagsAsync,
            ct).ConfigureAwait(false);
        Assert.Equal(2, multiSingle.Count);
        Assert.Equal([true, false], multiSingle.Flags);

        var multiList = await db.QueryMultipleAsync(
            [
                SqlQuery.From($"SELECT note FROM items WHERE id = {secondId}"),
                SqlQuery.From($"SELECT COUNT(*) FROM items WHERE is_active = {true}"),
            ],
            static async (grid, token) =>
            {
                var note = await grid.ReadSingleAsync(static r => r.GetString(0), token).ConfigureAwait(false);
                var active = await grid.ReadScalarAsync<int>(token).ConfigureAwait(false);
                return (note, active);
            },
            ct).ConfigureAwait(false);
        Assert.Equal(1, multiList.active);
        Assert.Equal("updated", multiList.note);
    }

    private static async Task<(int Count, IReadOnlyList<bool> Flags)> ReadCountAndFlagsAsync(SqlGridReader grid, CancellationToken token)
    {
        var count = await grid.ReadScalarAsync<int>(token).ConfigureAwait(false);
        var flags = await grid.ReadAsync(static r => r.GetBoolean(0), token).ConfigureAwait(false);
        return (count, flags);
    }

    [Fact]
    public async Task NestedSavepointsCallbacksAndSessionContextRestoreWork()
    {
        var db = CreateMemoryConnection();
        await using var lifetime = db.ConfigureAwait(false);
        await db.ExecuteAsync(SqlQuery.Raw("CREATE TABLE notes (id INTEGER PRIMARY KEY, body TEXT NOT NULL);"), Token);

        var events = new List<string>();
        await db.WithContextAsync(new DatabaseSessionContext("outer-actor", "req-outer"), async conn =>
        {
            Assert.Equal(new DatabaseSessionContext("outer-actor", "req-outer"), await ReadContextAsync(conn, Token).ConfigureAwait(false));
            DatabaseTransaction.Current!.AfterCommit(_ => { events.Add("outer-commit"); return Task.CompletedTask; });
            await conn.ExecuteAsync($"INSERT INTO notes (id, body) VALUES ({1}, {"kept"})", Token).ConfigureAwait(false);

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                conn.WithContextAsync(new DatabaseSessionContext("inner-actor", "req-inner"), async inner =>
                {
                    Assert.Equal(new DatabaseSessionContext("inner-actor", "req-inner"), await ReadContextAsync(inner, Token).ConfigureAwait(false));
                    DatabaseTransaction.Current!.AfterCommit(_ => { events.Add("inner-commit-dropped"); return Task.CompletedTask; });
                    DatabaseTransaction.Current!.AfterRollback(_ => { events.Add("inner-rollback"); return Task.CompletedTask; });
                    await inner.ExecuteAsync($"INSERT INTO notes (id, body) VALUES ({2}, {"rolled-back"})", Token).ConfigureAwait(false);
                    throw new InvalidOperationException("abort inner");
                }, Token)).ConfigureAwait(false);

            Assert.Equal(new DatabaseSessionContext("outer-actor", "req-outer"), await ReadContextAsync(conn, Token).ConfigureAwait(false));
            return 0;
        }, Token);

        Assert.Equal(["inner-rollback", "outer-commit"], events);
        var bodies = await db.QueryAsync(SqlQuery.Raw("SELECT body FROM notes ORDER BY id"), static r => r.GetString(0), Token);
        Assert.Equal(["kept"], bodies);
    }

    [Fact]
    public async Task MemoryDatabasesAreIsolatedAcrossDataSourcesAndSurvivePooledReads()
    {
        var first = CreateMemoryConnection();
        await using var firstLifetime = first.ConfigureAwait(false);
        var second = CreateMemoryConnection();
        await using var secondLifetime = second.ConfigureAwait(false);

        await first.ExecuteAsync(SqlQuery.Raw("CREATE TABLE t (v INTEGER NOT NULL); INSERT INTO t VALUES (7);"), Token);
        Assert.Equal(7, await first.ScalarAsync<int>(SqlQuery.Raw("SELECT v FROM t"), Token));

        var existsInSecond = await second.ScalarAsync<bool>(
            SqlQuery.Raw("SELECT EXISTS (SELECT 1 FROM sqlite_master WHERE type = 'table' AND name = 't')"), Token);
        Assert.False(existsInSecond);
    }

    [Fact]
    public async Task MissingFileThrowsClearErrorAndPragmasAndConcurrentWritersWork()
    {
        using var workspace = new TempWorkspace();
        var missingPath = Path.Combine(workspace.Root, "missing.sqlite");
        var missingDb = CreateFileConnection(missingPath, createFile: false);
        await using (missingDb.ConfigureAwait(false))
        {
            var error = await Assert.ThrowsAsync<FileNotFoundException>(() =>
                missingDb.ScalarAsync<int>(SqlQuery.Raw("SELECT 1"), Token));
            Assert.Contains("migrate", error.Message, StringComparison.OrdinalIgnoreCase);
        }

        var filePath = Path.Combine(workspace.Root, "concurrent.sqlite");
        var options = new DatabaseConnectionOptions("default", "sqlite", "", 0, filePath, "", new Larasharp.Framework.Support.Secret(""))
        {
            ForeignKeys = true,
            BusyTimeoutMilliseconds = 5000,
            JournalMode = "WAL",
            Synchronous = "NORMAL",
        };
        var driver = new SqliteDatabaseDriver();
        var source = (SqliteDataSource)driver.CreateDataSource(options);
        source.EnsureDatabaseFileExists();
        var db = new DatabaseConnection("default", driver, source);
        await using var dbLifetime = db.ConfigureAwait(false);

        Assert.Equal("WAL", (await db.ScalarAsync<string>(SqlQuery.Raw("PRAGMA journal_mode;"), Token))?.ToUpperInvariant());
        Assert.Equal(1, await db.ScalarAsync<int>(SqlQuery.Raw("PRAGMA foreign_keys;"), Token));
        Assert.Equal(5000, await db.ScalarAsync<int>(SqlQuery.Raw("PRAGMA busy_timeout;"), Token));
        Assert.Equal(1, await db.ScalarAsync<int>(SqlQuery.Raw("PRAGMA synchronous;"), Token));

        await db.ExecuteAsync(SqlQuery.Raw("CREATE TABLE writes (id INTEGER PRIMARY KEY AUTOINCREMENT, worker INTEGER NOT NULL);"), Token);
        var tasks = Enumerable.Range(0, 8).Select(worker => Task.Run(async () =>
        {
            for (var i = 0; i < 5; i++)
            {
                await db.TransactionAsync(async _ =>
                    await db.ExecuteAsync($"INSERT INTO writes (worker) VALUES ({worker})", Token).ConfigureAwait(false),
                    new TransactionOptions(Attempts: 5, RetryDelay: TimeSpan.FromMilliseconds(10)),
                    Token).ConfigureAwait(false);
            }
        }, Token));
        await Task.WhenAll(tasks);

        Assert.Equal(40, await db.ScalarAsync<int>(SqlQuery.Raw("SELECT COUNT(*) FROM writes"), Token));
    }

    [Fact]
    public async Task RetriesOnTransientSqliteBusyAndEmitsTelemetryAndRespectsCancellation()
    {
        var driver = new SqliteDatabaseDriver();
        Assert.True(driver.IsTransientFailure(new SqliteException("busy", 5)));
        Assert.True(driver.IsTransientFailure(new InvalidOperationException("wrapped", new SqliteException("locked", 6))));
        Assert.False(driver.IsTransientFailure(new SqliteException("syntax", 1)));

        var db = CreateMemoryConnection();
        await using var lifetime = db.ConfigureAwait(false);
        var attempts = 0;
        var result = await db.TransactionAsync(_ =>
        {
            attempts++;
            if (attempts < 3)
                throw new SqliteException("database is locked", 5);
            return Task.FromResult(42);
        }, new TransactionOptions(Attempts: 4, RetryDelay: TimeSpan.FromMilliseconds(1)), Token);
        Assert.Equal(42, result);
        Assert.Equal(3, attempts);

        var spans = new ConcurrentQueue<string>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "Larasharp.Database",
            Sample = (ref _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity => spans.Enqueue(activity.DisplayName),
        };
        ActivitySource.AddActivityListener(listener);
        Assert.Equal(1, await db.ScalarAsync<int>(SqlQuery.Raw("SELECT 1"), Token));
        Assert.Contains("db.scalar", spans);

        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => db.ScalarAsync<int>(SqlQuery.Raw("SELECT 1"), cts.Token));
    }

    [Fact]
    public void DriverValidationAndQuotingEnforceGuards()
    {
        var driver = new SqliteDatabaseDriver();
        Assert.Equal("\"user\"\"name\"", driver.QuoteIdentifier("user\"name"));
        Assert.Throws<ArgumentException>(() => driver.QuoteIdentifier("bad\0name"));
        Assert.Throws<ArgumentOutOfRangeException>(() => driver.FormatParameter(-1));

        var param = new SqliteParameter();
        driver.BindParameter(param, 2, new SqlParameter("hello", DbType.String, "unknown"));
        Assert.Equal("@p2", param.ParameterName);
        Assert.Equal("hello", param.Value);
        Assert.Equal(DbType.String, param.DbType);
        driver.BindParameter(param, 0, new SqlParameter("plain"));
        Assert.Throws<ArgumentOutOfRangeException>(() => driver.BindParameter(param, -1, "x"));

        var baseOpts = new DatabaseConnectionOptions("default", "sqlite", "", 0, ":memory:", "", new Larasharp.Framework.Support.Secret(""));
        Assert.Throws<InvalidDataException>(() => driver.CreateDataSource(baseOpts, useReadReplica: true));
        Assert.Throws<InvalidDataException>(() => driver.CreateDataSource(baseOpts with { ReadHosts = ["replica"] }));
        Assert.Throws<InvalidDataException>(() => driver.CreateDataSource(baseOpts with { SslMode = "Require" }));
        Assert.Throws<InvalidDataException>(() => driver.CreateDataSource(baseOpts with { JournalMode = "INVALID" }));
        Assert.Throws<InvalidDataException>(() => driver.CreateDataSource(baseOpts with { Synchronous = "INVALID" }));
        Assert.Throws<InvalidDataException>(() => driver.CreateDataSource(baseOpts with { BusyTimeoutMilliseconds = -1 }));
        Assert.Throws<InvalidDataException>(() => driver.CreateDataSource(baseOpts with { CommandTimeoutSeconds = -1 }));
        Assert.Throws<InvalidDataException>(() => driver.CreateDataSource(baseOpts with { Database = "" }));
        Assert.Throws<InvalidDataException>(() => driver.CreateDataSource(
            DatabaseConnectionOptions.FromConnectionString("default", "sqlite", "Mode=ReadWrite")));
    }

    [Fact]
    public void CoversConnectionStringOptionsAndSyncOpenDispose()
    {
        using var workspace = new TempWorkspace();
        var driver = new SqliteDatabaseDriver();

        var memOpts = DatabaseConnectionOptions.FromConnectionString("m", "sqlite", "Data Source=:memory:") with
        {
            CommandTimeoutSeconds = 15,
            BusyTimeoutMilliseconds = 1000,
            JournalMode = "MEMORY",
        };
        using (var memSource = (SqliteDataSource)driver.CreateDataSource(memOpts))
        {
            Assert.NotEmpty(memSource.ConnectionString);
            memSource.EnsureDatabaseFileExists();
            using var created = memSource.CreateConnection();
            Assert.NotNull(created);
            using var opened = memSource.OpenConnection();
            Assert.Equal(ConnectionState.Open, opened.State);
            memSource.Dispose();
        }

        var relPath = "sub/connstr.sqlite";
        var fileOpts = DatabaseConnectionOptions.FromConnectionString("f", "sqlite", $"Data Source={relPath};Mode=ReadWrite") with
        {
            BasePath = workspace.Root,
            Synchronous = "FULL",
            CommandTimeoutSeconds = 10,
        };
        using var fileSource = (SqliteDataSource)driver.CreateDataSource(fileOpts);
        fileSource.EnsureDatabaseFileExists();
        using var syncConn = fileSource.OpenConnection();
        Assert.Equal(ConnectionState.Open, syncConn.State);
    }

    [Fact]
    public async Task CoversAsyncDoubleDisposeAndNullContextRestore()
    {
        var driver = new SqliteDatabaseDriver();
        var fileSource = (SqliteDataSource)driver.CreateDataSource(
            DatabaseConnectionOptions.FromConnectionString("m", "sqlite", "Data Source=:memory:"));
        await fileSource.DisposeAsync();
        await fileSource.DisposeAsync();
        Assert.Throws<ObjectDisposedException>(() => fileSource.OpenConnection());

        var db = CreateMemoryConnection();
        await using var dbLifetime = db.ConfigureAwait(false);
        await db.TransactionAsync(async tx =>
        {
            Assert.Null(SqliteDatabaseDriver.GetSessionContext(tx.Transaction));
            await db.WithContextAsync(new DatabaseSessionContext("actor", "req"), async inner =>
            {
                Assert.NotNull(await ReadContextAsync(inner, Token).ConfigureAwait(false));
                return 0;
            }, Token).ConfigureAwait(false);
            Assert.Null(SqliteDatabaseDriver.GetSessionContext(tx.Transaction));
        }, cancellationToken: Token);
    }

    [Fact]
    public async Task NestedWithContextSuccessFollowedByOuterFailurePreservesOriginalExceptionWithSqlDriver()
    {
        using var workspace = new TempWorkspace();
        var sqlContextDriver = new SqliteTestFixture.HookedSqliteDriver(ApplySqlContextAsync, ReadSqlContextAsync);
        var db = SqliteTestFixture.OpenFileDb(Path.Combine(workspace.Root, "sql_ctx.sqlite"), driverOverride: sqlContextDriver);
        await using var lifetime = db.ConfigureAwait(false);

        await db.ExecuteAsync(SqlQuery.Raw("CREATE TABLE _ctx (id INTEGER PRIMARY KEY CHECK (id = 1), actor TEXT, request_id TEXT);"), Token);

        var outerError = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            db.WithContextAsync(new DatabaseSessionContext("outer", "req-1"), async conn =>
            {
                await conn.WithContextAsync(new DatabaseSessionContext("inner", "req-2"), async inner =>
                {
                    Assert.Equal("inner", await inner.ScalarAsync<string>(SqlQuery.Raw("SELECT actor FROM _ctx WHERE id = 1"), Token).ConfigureAwait(false));
                    return 0;
                }, Token).ConfigureAwait(false);

                Assert.Equal("outer", await conn.ScalarAsync<string>(SqlQuery.Raw("SELECT actor FROM _ctx WHERE id = 1"), Token).ConfigureAwait(false));
                throw new InvalidOperationException("outer-boom");
            }, Token));

        Assert.Equal("outer-boom", outerError.Message);
    }

    [Fact]
    public async Task TimestampsNormalizeToUtcAndSortCorrectlyAcrossOffsetsAndPrecisions()
    {
        using var workspace = new TempWorkspace();
        var filePath = Path.Combine(workspace.Root, "timestamps.sqlite");
        var db = CreateFileConnection(filePath, createFile: true);
        await using var lifetime = db.ConfigureAwait(false);

        await db.ExecuteAsync(SqlQuery.Raw("""
            CREATE TABLE events (
                id INTEGER PRIMARY KEY,
                occurred_at TEXT NOT NULL DEFAULT (strftime('%Y-%m-%dT%H:%M:%f0000Z', 'now')),
                stamp_utc TEXT,
                stamp_local TEXT,
                stamp_unspec TEXT
            );
            """), Token);

        var t1 = new DateTimeOffset(2026, 5, 10, 14, 30, 45, 0, TimeSpan.FromHours(8));       // 06:30:45.0000000Z
        var t2 = new DateTimeOffset(2026, 5, 10, 1, 30, 45, 250, TimeSpan.FromHours(-5));    // 06:30:45.2500000Z
        var t3 = new DateTimeOffset(2026, 5, 10, 6, 30, 45, TimeSpan.Zero).AddTicks(2500010); // 06:30:45.2500010Z
        var t4 = new DateTimeOffset(2026, 5, 10, 6, 30, 45, 500, TimeSpan.Zero);             // 06:30:45.5000000Z

        await db.ExecuteAsync($"INSERT INTO events (id, occurred_at) VALUES ({3}, {t3})", Token);
        await db.ExecuteAsync($"INSERT INTO events (id, occurred_at) VALUES ({1}, {t1})", Token);
        await db.ExecuteAsync($"INSERT INTO events (id, occurred_at) VALUES ({4}, {t4})", Token);
        await db.ExecuteAsync($"INSERT INTO events (id, occurred_at) VALUES ({2}, {t2})", Token);

        var ordered = await db.QueryAsync(
            SqlQuery.Raw("SELECT id FROM events ORDER BY occurred_at ASC"),
            static r => r.GetInt32(0),
            Token);
        Assert.Equal([1, 2, 3, 4], ordered);

        var sameAsT1 = new DateTimeOffset(2026, 5, 10, 6, 30, 45, 0, TimeSpan.Zero);
        Assert.Equal(1, await db.ScalarAsync<int>($"SELECT id FROM events WHERE occurred_at = {sameAsT1}", Token));

        var utcDt = new DateTime(2026, 5, 10, 6, 30, 45, DateTimeKind.Utc);
        var localDt = utcDt.ToLocalTime();
        var unspecDt = new DateTime(2026, 5, 10, 14, 30, 45, DateTimeKind.Unspecified);
        await db.ExecuteAsync($"INSERT INTO events (id, stamp_utc, stamp_local, stamp_unspec) VALUES ({5}, {utcDt}, {localDt}, {unspecDt})", Token);

        var defaultStamp = await db.ScalarAsync<string>(SqlQuery.Raw("SELECT occurred_at FROM events WHERE id = 5"), Token);
        Assert.NotNull(defaultStamp);
        Assert.Matches(@"^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{7}Z$", defaultStamp);
        Assert.Equal("2026-05-10T06:30:45.0000000Z", await db.ScalarAsync<string>(SqlQuery.Raw("SELECT stamp_utc FROM events WHERE id = 5"), Token));
        Assert.Equal("2026-05-10T06:30:45.0000000Z", await db.ScalarAsync<string>(SqlQuery.Raw("SELECT stamp_local FROM events WHERE id = 5"), Token));
        Assert.Equal("2026-05-10T14:30:45.0000000", await db.ScalarAsync<string>(SqlQuery.Raw("SELECT stamp_unspec FROM events WHERE id = 5"), Token));

        // Exact decimal round-trip through TEXT and negative / >= 24h TimeSpan rejection on translated time CHECK.
        await db.ExecuteAsync(SqlQuery.Raw("CREATE TABLE exact_vals (id INT PRIMARY KEY NOT NULL, amt TEXT NOT NULL, t TEXT CHECK (t IS NULL OR (typeof(t) = 'text' AND time(t) IS NOT NULL)));"), Token);
        const decimal highPrecision = 12345678901234567.89m;
        await db.ExecuteAsync($"INSERT INTO exact_vals (id, amt, t) VALUES ({1}, {highPrecision}, {new TimeSpan(9, 30, 0)})", Token);
        Assert.Equal("12345678901234567.89", await db.ScalarAsync<string>(SqlQuery.Raw("SELECT amt FROM exact_vals WHERE id = 1"), Token));
        Assert.Equal(highPrecision, await db.ScalarAsync<decimal>(SqlQuery.Raw("SELECT amt FROM exact_vals WHERE id = 1"), Token));
        await Assert.ThrowsAsync<Microsoft.Data.Sqlite.SqliteException>(() =>
            db.ExecuteAsync($"INSERT INTO exact_vals (id, amt, t) VALUES ({2}, {1m}, {TimeSpan.FromHours(-1)})", Token));
        await Assert.ThrowsAsync<Microsoft.Data.Sqlite.SqliteException>(() =>
            db.ExecuteAsync($"INSERT INTO exact_vals (id, amt, t) VALUES ({3}, {1m}, {TimeSpan.FromHours(24)})", Token));
    }

    [Fact]
    public async Task BusyTimeoutBoundsLockWaitWithoutInterruptingLongQueries()
    {
        using var workspace = new TempWorkspace();
        var filePath = Path.Combine(workspace.Root, "busy.sqlite");
        var driver = new SqliteDatabaseDriver();
        var options = new DatabaseConnectionOptions("default", "sqlite", "", 0, filePath, "", new Larasharp.Framework.Support.Secret(""))
        {
            BusyTimeoutMilliseconds = 200,
        };
        var source = (SqliteDataSource)driver.CreateDataSource(options);
        source.EnsureDatabaseFileExists();
        var db = new DatabaseConnection("default", driver, source);
        await using var lifetime = db.ConfigureAwait(false);

        await db.ExecuteAsync(SqlQuery.Raw("CREATE TABLE busy_items (id INTEGER PRIMARY KEY, val TEXT NOT NULL);"), Token);

        // Hold an exclusive write lock on a separate connection.
        var blocker = new SqliteConnection($"Data Source={filePath};Mode=ReadWrite;Pooling=false");
        await using (blocker.ConfigureAwait(false))
        {
            await blocker.OpenAsync(Token);
            var blockerTx = await blocker.BeginTransactionAsync(Token);
            await using (blockerTx.ConfigureAwait(false))
            {
                var cmd = blocker.CreateCommand();
                await using (cmd.ConfigureAwait(false))
                {
                    cmd.Transaction = (SqliteTransaction)blockerTx;
                    cmd.CommandText = "INSERT INTO busy_items (val) VALUES ('locked');";
                    await cmd.ExecuteNonQueryAsync(Token);
                }

                var started = Stopwatch.GetTimestamp();
                var busyError = await Assert.ThrowsAsync<SqliteException>(() =>
                    db.ExecuteAsync(SqlQuery.Raw("INSERT INTO busy_items (val) VALUES ('contender');"), Token));
                var elapsed = Stopwatch.GetElapsedTime(started);
                Assert.Equal(5, busyError.SqliteErrorCode);
                Assert.True(elapsed < TimeSpan.FromSeconds(15), $"Expected quick busy timeout, took {elapsed}.");

                await blockerTx.CommitAsync(Token);
            }
        }

        // Ordinary long-running query is NOT cut short by DB_BUSY_TIMEOUT=200.
        var count = await db.ScalarAsync<long>(SqlQuery.Raw("""
            WITH RECURSIVE cnt(x) AS (
                SELECT 1
                UNION ALL
                SELECT x + 1 FROM cnt WHERE x < 500000
            )
            SELECT SUM(x) FROM cnt;
            """), Token);
        Assert.Equal(125000250000L, count);
    }

    [Fact]
    public async Task CoversReadOnlyModeMissingModeQueryOnlyPoolResetAndScalarEnumBlobGuid()
    {
        using var workspace = new TempWorkspace();
        var driver = new SqliteDatabaseDriver();

        // Connection string without Mode must NOT silently create a missing file.
        var missingPath = Path.Combine(workspace.Root, "no_mode_missing.sqlite");
        var noModeOpts = DatabaseConnectionOptions.FromConnectionString("nomode", "sqlite", $"Data Source={missingPath}");
        var noModeDb = new DatabaseConnection("nomode", driver, driver.CreateDataSource(noModeOpts));
        await using (noModeDb.ConfigureAwait(false))
        {
            await Assert.ThrowsAsync<FileNotFoundException>(() => noModeDb.ScalarAsync<int>(SqlQuery.Raw("SELECT 1"), Token));
            Assert.False(File.Exists(missingPath));
        }

        // Create a real file, populate enum + BLOB Guid, then test query_only reset and Mode=ReadOnly.
        var filePath = Path.Combine(workspace.Root, "features.sqlite");
        var rwDb = CreateFileConnection(filePath, createFile: true);
        var blobGuid = Guid.NewGuid();
        await using (rwDb.ConfigureAwait(false))
        {
            await rwDb.ExecuteAsync(SqlQuery.Raw("CREATE TABLE items (id BLOB PRIMARY KEY, status INTEGER NOT NULL);"), Token);
            await rwDb.ExecuteAsync($"INSERT INTO items (id, status) VALUES ({blobGuid.ToByteArray()}, {SampleStatus.Archived})", Token);

            Assert.Equal(blobGuid, await rwDb.ScalarAsync<Guid>(SqlQuery.Raw("SELECT id FROM items"), Token));
            Assert.Equal(SampleStatus.Archived, await rwDb.ScalarAsync<SampleStatus>(SqlQuery.Raw("SELECT status FROM items"), Token));
            Assert.Equal(SampleStatus.Archived, await rwDb.ScalarAsync<SampleStatus?>(SqlQuery.Raw("SELECT status FROM items"), Token));

            // PRAGMA query_only = ON must not leak through the pool.
            await rwDb.ExecuteAsync(SqlQuery.Raw("PRAGMA query_only = ON;"), Token);
            var extraGuid = Guid.NewGuid();
            Assert.Equal(1, await rwDb.ExecuteAsync($"INSERT INTO items (id, status) VALUES ({extraGuid.ToByteArray()}, {SampleStatus.Draft})", Token));
        }

        // Mode=ReadOnly connection string succeeds without failing on journal_mode=WAL.
        var roOpts = DatabaseConnectionOptions.FromConnectionString("ro", "sqlite", $"Data Source={filePath};Mode=ReadOnly");
        var roDb = new DatabaseConnection("ro", driver, driver.CreateDataSource(roOpts));
        await using (roDb.ConfigureAwait(false))
        {
            Assert.Equal(2, await roDb.ScalarAsync<int>(SqlQuery.Raw("SELECT COUNT(*) FROM items"), Token));
        }
    }

    private static async Task ApplySqlContextAsync(
        DbConnection connection,
        DbTransaction transaction,
        DatabaseSessionContext? context,
        CancellationToken cancellationToken)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = "INSERT OR REPLACE INTO _ctx (id, actor, request_id) VALUES (1, @p0, @p1);";
        var p0 = cmd.CreateParameter();
        p0.ParameterName = "@p0";
        p0.Value = (object?)context?.Actor ?? DBNull.Value;
        cmd.Parameters.Add(p0);
        var p1 = cmd.CreateParameter();
        p1.ParameterName = "@p1";
        p1.Value = (object?)context?.RequestId ?? DBNull.Value;
        cmd.Parameters.Add(p1);
        await cmd.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    [Fact]
    public void BindsArraysAndListsOfScalarsAndTypedIdsAsJsonWithoutReflection()
    {
        var driver = new SqliteDatabaseDriver();
        var guid = Guid.Parse("aaaaaaaa-bbbb-4ccc-8ddd-eeeeeeeeeeee");
        var entityId = Larasharp.Framework.Support.EntityId<string>.New();
        var legacyId = new Larasharp.Framework.Support.LegacyId<string>(42);
        var ulidId = Larasharp.Framework.Support.UlidId<string>.New();

        int[] ints = [1, 2, 3];
        long[] longs = [10L, 20L];
        AssertBoundJson(driver, ints, "[1,2,3]");
        AssertBoundJson(driver, new List<int?> { 1, null, 3 }, "[1,null,3]");
        AssertBoundJson(driver, longs, "[10,20]");
        AssertBoundJson(driver, new long?[] { 10L, null }, "[10,null]");
        AssertBoundJson(driver, new List<string?> { "a", null, "b" }, """["a",null,"b"]""");
        AssertBoundJson(driver, new[] { guid }, $"[\"{guid:D}\"]");
        AssertBoundJson(driver, new Guid?[] { guid, null }, $"[\"{guid:D}\",null]");
        AssertBoundJson(driver, new[] { ulidId.Value }, $"[\"{ulidId.Value}\"]");
        AssertBoundJson(driver, new Larasharp.Framework.Support.Ulid?[] { ulidId.Value, null }, $"[\"{ulidId.Value}\",null]");
        AssertBoundJson(driver, new[] { entityId }, $"[\"{entityId.Value:D}\"]");
        AssertBoundJson(driver, new[] { legacyId, null }, "[42,null]");
        AssertBoundJson(driver, new List<Larasharp.Framework.Support.UlidId<string>> { ulidId }, $"[\"{ulidId.Value}\"]");
        AssertBoundJson(driver, Array.Empty<int>(), "[]");
    }

    private static void AssertBoundJson(SqliteDatabaseDriver driver, object value, string expectedJson)
    {
        using var conn = new Microsoft.Data.Sqlite.SqliteConnection("Data Source=:memory:");
        using var cmd = conn.CreateCommand();
        var param = cmd.CreateParameter();
        driver.BindParameter(param, 0, value);
        Assert.Equal(expectedJson, param.Value);
    }

    private static async Task<DatabaseSessionContext?> ReadSqlContextAsync(
        DbConnection connection,
        DbTransaction transaction,
        CancellationToken cancellationToken)
    {
        using var cmd = connection.CreateCommand();
        cmd.Transaction = transaction;
        cmd.CommandText = "SELECT actor, request_id FROM _ctx WHERE id = 1;";
        using var reader = await cmd.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
            || await reader.IsDBNullAsync(0, cancellationToken).ConfigureAwait(false)
            || await reader.IsDBNullAsync(1, cancellationToken).ConfigureAwait(false))
            return null;
        return new DatabaseSessionContext(reader.GetString(0), reader.GetString(1));
    }

    private static Task<DatabaseSessionContext?> ReadContextAsync(IDatabaseConnection conn, CancellationToken ct) =>
        conn.WithRawConnectionAsync((_, tx, _) => Task.FromResult(SqliteDatabaseDriver.GetSessionContext(tx!)), cancellationToken: ct);

    private static DatabaseConnection CreateMemoryConnection()
    {
        var driver = new SqliteDatabaseDriver();
        var options = new DatabaseConnectionOptions("default", "sqlite", "", 0, ":memory:", "", new Larasharp.Framework.Support.Secret(""));
        return new DatabaseConnection("default", driver, driver.CreateDataSource(options));
    }

    private static DatabaseConnection CreateFileConnection(string path, bool createFile)
    {
        var driver = new SqliteDatabaseDriver();
        var options = new DatabaseConnectionOptions("default", "sqlite", "", 0, path, "", new Larasharp.Framework.Support.Secret(""));
        var source = (SqliteDataSource)driver.CreateDataSource(options);
        if (createFile)
            source.EnsureDatabaseFileExists();
        return new DatabaseConnection("default", driver, source);
    }
}
