using Larasharp.App.Bootstrap;
using Larasharp.Framework.Bootstrap;
using Larasharp.Framework.Cache;
using Larasharp.Framework.Configuration;
using Larasharp.Framework.Console.Commands;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Queue;
using Larasharp.Framework.Queue.Drivers;
using Larasharp.Framework.Testing;
using Larasharp.Framework.Validation.Contracts;
using Larasharp.Tests.Support.Core;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Xunit;

namespace Larasharp.Tests.Unit.Database;

public sealed partial class SqliteBootstrapAndVerifierTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [SqlRow]
    private sealed partial record UserSchemaRow(
        long Id,
        int Age,
        bool Active,
        Guid ExternalId,
        string Email,
        string? Bio,
        double Score,
        byte[] Avatar);

    [SqlRow]
    private sealed partial record NonNullableBioRow(long Id, string Bio);

    [SqlRow]
    private sealed partial record WrongTypeRow(int Email);

    [Fact]
    public void ConfigurationAcceptsSqliteWithoutHostOrPasswordAndRejectsUnsupportedOptions()
    {
        var env = BaseSqliteEnv();
        var options = ApplicationOptions.FromEnvironment(env);
        Assert.True(options.DatabaseConfigured);
        Assert.Equal("sqlite", options.Database.Driver);
        Assert.Equal("database/app.sqlite", options.Database.Database);
        Assert.True(options.Database.ForeignKeys);
        Assert.Equal(5000, options.Database.BusyTimeoutMilliseconds);
        Assert.Equal("WAL", options.Database.JournalMode);
        Assert.Equal("NORMAL", options.Database.Synchronous);

        Assert.Throws<InvalidDataException>(() => ApplicationOptions.FromEnvironment(With(env, "DB_READ_HOSTS", "replica")));
        Assert.Throws<InvalidDataException>(() => ApplicationOptions.FromEnvironment(With(env, "DB_SSLMODE", "Require")));
        Assert.Throws<InvalidDataException>(() => ApplicationOptions.FromEnvironment(With(env, "DB_JOURNAL_MODE", "BOGUS")));
        Assert.Throws<InvalidDataException>(() => ApplicationOptions.FromEnvironment(With(env, "DB_SYNCHRONOUS", "BOGUS")));
        Assert.Throws<InvalidDataException>(() => ApplicationOptions.FromEnvironment(With(env, "DB_BUSY_TIMEOUT", "-1")));

        var cacheError = Assert.Throws<InvalidDataException>(() => ApplicationOptions.FromEnvironment(With(env, "CACHE_STORE", "database")));
        Assert.Contains("CACHE_STORE=database", cacheError.Message, StringComparison.Ordinal);
        Assert.Contains("array", cacheError.Message, StringComparison.Ordinal);

        var queueError = Assert.Throws<InvalidDataException>(() => ApplicationOptions.FromEnvironment(With(env, "QUEUE_CONNECTION", "database")));
        Assert.Contains("QUEUE_CONNECTION=database", queueError.Message, StringComparison.Ordinal);
        Assert.Contains("sync", queueError.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void PostgresCacheProviderGivesClearErrorWithoutNpgsqlDataSource()
    {
        var services = new ServiceCollection();
        new PostgresCacheServiceProvider().Register(services);
        using var provider = services.BuildServiceProvider();
        var error = Assert.Throws<InvalidOperationException>(() =>
            provider.GetRequiredKeyedService<Larasharp.Framework.Cache.Contracts.ICacheDriver>("database"));
        Assert.Contains("CACHE_STORE=database", error.Message, StringComparison.Ordinal);
        Assert.Contains("array", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DatabaseRuleCheckerHandlesTypeAffinityGuidsBooleansAndNeverFailsOpen()
    {
        var db = CreateInMemoryDb();
        await using var lifetime = db.ConfigureAwait(false);

        await db.ExecuteAsync(SqlQuery.Raw("""
            CREATE TABLE users (
                id INTEGER PRIMARY KEY,
                external_id TEXT NOT NULL,
                lower_id TEXT NOT NULL,
                code TEXT NOT NULL,
                email TEXT NOT NULL,
                active INTEGER NOT NULL,
                deleted_at TEXT
            );
            """), Token);

        var guidA = Guid.NewGuid();
        var guidB = Guid.NewGuid();
        await db.ExecuteAsync($"""
            INSERT INTO users (id, external_id, lower_id, code, email, active, deleted_at)
            VALUES ({42}, {guidA}, {guidB.ToString("D")}, {"42"}, {"ada@example.test"}, {true}, {(string?)null})
            """, Token);

        var checker = new DatabaseRuleChecker(db);

        // Text parameter compared against INTEGER column and int parameter compared against TEXT column.
        Assert.True(await checker.ExistsAsync(new DatabaseRuleQuery("users", "id", "42"), Token));
        Assert.False(await checker.ExistsAsync(new DatabaseRuleQuery("users", "id", "not-a-number"), Token));
        Assert.True(await checker.ExistsAsync(new DatabaseRuleQuery("users", "code", 42), Token));

        // GUID matching works regardless of uppercase/lowercase storage so unique never fails open.
        Assert.True(await checker.ExistsAsync(new DatabaseRuleQuery("users", "external_id", guidA), Token));
        Assert.True(await checker.ExistsAsync(new DatabaseRuleQuery("users", "external_id", guidA.ToString("D")), Token));
        Assert.True(await checker.ExistsAsync(new DatabaseRuleQuery("users", "lower_id", guidB), Token));
        Assert.True(await checker.ExistsAsync(new DatabaseRuleQuery("users", "lower_id", guidB.ToString("D").ToUpperInvariant()), Token));

        // IgnoreValue works with both integer and GUID columns.
        Assert.False(await checker.ExistsAsync(new DatabaseRuleQuery("users", "email", "ada@example.test", IgnoreValue: 42), Token));
        Assert.False(await checker.ExistsAsync(new DatabaseRuleQuery("users", "email", "ada@example.test", IgnoreValue: guidA, IgnoreColumn: "external_id"), Token));

        // Boolean and NULL clauses work accurately.
        Assert.True(await checker.ExistsAsync(new DatabaseRuleQuery("users", "email", "ada@example.test", Clauses:
        [
            new DatabaseRuleClause(DatabaseRuleClauseKind.Equals, "active", true),
            new DatabaseRuleClause(DatabaseRuleClauseKind.IsNull, "deleted_at"),
        ]), Token));
        Assert.False(await checker.ExistsAsync(new DatabaseRuleQuery("users", "email", "ada@example.test", Clauses:
        [
            new DatabaseRuleClause(DatabaseRuleClauseKind.Equals, "active", false),
        ]), Token));
    }

    [Fact]
    public async Task DatabaseRuleCheckerHandlesBooleansBlobGuidsDecimalsTimestampsAndUntypedWithoutFalseMatches()
    {
        using var workspace = new TempWorkspace();
        var db = CreateFileDb(Path.Combine(workspace.Root, "rules.sqlite"));
        await using var lifetime = db.ConfigureAwait(false);

        await db.ExecuteAsync(SqlQuery.Raw("""
            CREATE TABLE records (
                id INTEGER PRIMARY KEY,
                flag INTEGER NOT NULL,
                text_flag TEXT NOT NULL,
                text_one TEXT NOT NULL,
                blob_guid BLOB NOT NULL,
                nodash_guid TEXT NOT NULL,
                price_num NUMERIC NOT NULL,
                version_txt TEXT NOT NULL,
                created_at TEXT NOT NULL,
                offset_at TEXT NOT NULL,
                untyped_col,
                padded_txt TEXT NOT NULL
            );
            """), Token);

        var blobGuid = Guid.NewGuid();
        var noDashGuid = Guid.NewGuid();
        var instant = new DateTimeOffset(2026, 5, 10, 14, 30, 45, 0, TimeSpan.FromHours(8)); // 06:30:45Z
        await db.ExecuteAsync($"""
            INSERT INTO records (id, flag, text_flag, text_one, blob_guid, nodash_guid, price_num, version_txt, created_at, offset_at, untyped_col, padded_txt)
            VALUES ({1}, {1}, {"true"}, {"1"}, {blobGuid.ToByteArray()}, {noDashGuid.ToString("N")}, {1.10m}, {"1.1"}, {instant}, {"2026-05-10T14:30:45+08:00"}, {42}, {"0042"})
            """, Token);

        var checker = new DatabaseRuleChecker(db);

        // "true"/"false" against INTEGER booleans as value and clause.
        Assert.True(await checker.ExistsAsync(new DatabaseRuleQuery("records", "flag", "true"), Token));
        Assert.False(await checker.ExistsAsync(new DatabaseRuleQuery("records", "flag", "false"), Token));
        Assert.True(await checker.ExistsAsync(new DatabaseRuleQuery("records", "id", 1, Clauses:
        [
            new DatabaseRuleClause(DatabaseRuleClauseKind.Equals, "flag", "true"),
            new DatabaseRuleClause(DatabaseRuleClauseKind.NotEquals, "flag", "false"),
        ]), Token));

        // String input against TEXT cells is exact only: "true" matches "true" and does NOT match "1"; CLR bool true matches both.
        Assert.True(await checker.ExistsAsync(new DatabaseRuleQuery("records", "text_flag", "true"), Token));
        Assert.False(await checker.ExistsAsync(new DatabaseRuleQuery("records", "text_flag", 1), Token));
        Assert.False(await checker.ExistsAsync(new DatabaseRuleQuery("records", "text_one", "true"), Token));
        Assert.True(await checker.ExistsAsync(new DatabaseRuleQuery("records", "text_one", true), Token));
        Assert.True(await checker.ExistsAsync(new DatabaseRuleQuery("records", "text_flag", true), Token));

        // Guids stored as BLOB or text without dashes, including ignore.
        Assert.True(await checker.ExistsAsync(new DatabaseRuleQuery("records", "blob_guid", blobGuid), Token));
        Assert.True(await checker.ExistsAsync(new DatabaseRuleQuery("records", "blob_guid", blobGuid.ToString("D")), Token));
        Assert.False(await checker.ExistsAsync(new DatabaseRuleQuery("records", "id", 1, IgnoreValue: blobGuid, IgnoreColumn: "blob_guid"), Token));
        Assert.True(await checker.ExistsAsync(new DatabaseRuleQuery("records", "nodash_guid", noDashGuid), Token));
        Assert.True(await checker.ExistsAsync(new DatabaseRuleQuery("records", "nodash_guid", noDashGuid.ToString("D")), Token));
        Assert.False(await checker.ExistsAsync(new DatabaseRuleQuery("records", "id", 1, IgnoreValue: noDashGuid.ToString("D"), IgnoreColumn: "nodash_guid"), Token));

        // "1.10" matches numerically equal decimals in NUMERIC; on TEXT, string "1.10" is exact while CLR 1.10m matches "1.1".
        Assert.True(await checker.ExistsAsync(new DatabaseRuleQuery("records", "price_num", "1.10"), Token));
        Assert.True(await checker.ExistsAsync(new DatabaseRuleQuery("records", "price_num", 1.10m), Token));
        Assert.False(await checker.ExistsAsync(new DatabaseRuleQuery("records", "version_txt", "1.10"), Token));
        Assert.True(await checker.ExistsAsync(new DatabaseRuleQuery("records", "version_txt", 1.10m), Token));

        // Same instant with another offset or ISO T...Z form.
        var minusFive = new DateTimeOffset(2026, 5, 10, 1, 30, 45, 0, TimeSpan.FromHours(-5));
        Assert.True(await checker.ExistsAsync(new DatabaseRuleQuery("records", "created_at", minusFive), Token));
        Assert.True(await checker.ExistsAsync(new DatabaseRuleQuery("records", "created_at", "2026-05-10T06:30:45Z"), Token));
        Assert.True(await checker.ExistsAsync(new DatabaseRuleQuery("records", "offset_at", "2026-05-10T06:30:45Z"), Token));
        Assert.True(await checker.ExistsAsync(new DatabaseRuleQuery("records", "offset_at", minusFive), Token));

        // "42" against an untyped column without false-matching "0042" in TEXT.
        Assert.True(await checker.ExistsAsync(new DatabaseRuleQuery("records", "untyped_col", "42"), Token));
        Assert.False(await checker.ExistsAsync(new DatabaseRuleQuery("records", "padded_txt", "42"), Token));
    }

    [Fact]
    public async Task StatusPretendAndAboutPrintSafeActionableMessagesWithoutAbsolutePaths()
    {
        using var workspace = new TempWorkspace();
        var migrationsDir = Path.Combine(workspace.Root, "database", "migrations", "sqlite");
        Directory.CreateDirectory(migrationsDir);
        await File.WriteAllTextAsync(Path.Combine(migrationsDir, "20260101000000_items.sql"), """
            -- +migrate Up
            CREATE TABLE items (id INTEGER PRIMARY KEY);
            -- +migrate Down
            DROP TABLE items;
            """, Token);

        var absDbPath = Path.Combine(workspace.Root, "database", "fresh_app.sqlite");
        var env = With(BaseSqliteEnv(), "DB_DATABASE", absDbPath);
        workspace.WriteOwnerOnly(".env", string.Join('\n', env.Select(pair => $"{pair.Key}={pair.Value}")) + "\n");

        var definition = Application.Configure();
        var kernel = definition.CreateConsole(workspace.Root);

        // migrate:status on a new app prints instruction to run migrate and never prints an absolute path.
        using (var statusOut = new StringWriter())
        using (var statusErr = new StringWriter())
        {
            Assert.NotEqual(0, await kernel.RunAsync(["migrate:status"], statusOut, statusErr));
            var errText = statusErr.ToString();
            Assert.Contains("migrate", errText, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(workspace.Root, errText, StringComparison.Ordinal);
        }

        // migrate --pretend works on a new app without creating the SQLite file.
        using (var pretendOut = new StringWriter())
        using (var pretendErr = new StringWriter())
        {
            Assert.Equal(0, await kernel.RunAsync(["migrate", "--pretend"], pretendOut, pretendErr));
            Assert.Contains("[pretend] 20260101000000_items.sql", pretendOut.ToString(), StringComparison.Ordinal);
            Assert.False(File.Exists(absDbPath));
        }

        // about with CACHE_STORE=database prints the guard message.
        workspace.WriteOwnerOnly(".env", string.Join('\n', With(BaseSqliteEnv(), "CACHE_STORE", "database").Select(pair => $"{pair.Key}={pair.Value}")) + "\n");
        using (var aboutOut = new StringWriter())
        using (var aboutErr = new StringWriter())
        {
            Assert.NotEqual(0, await kernel.RunAsync(["about"], aboutOut, aboutErr));
            Assert.Contains("CACHE_STORE=database requires PostgreSQL", aboutErr.ToString(), StringComparison.Ordinal);
        }

        // about with QUEUE_CONNECTION=database prints the guard message.
        workspace.WriteOwnerOnly(".env", string.Join('\n', With(BaseSqliteEnv(), "QUEUE_CONNECTION", "database").Select(pair => $"{pair.Key}={pair.Value}")) + "\n");
        using (var aboutOut = new StringWriter())
        using (var aboutErr = new StringWriter())
        {
            Assert.NotEqual(0, await kernel.RunAsync(["about"], aboutOut, aboutErr));
            Assert.Contains("QUEUE_CONNECTION=database requires PostgreSQL", aboutErr.ToString(), StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task SqliteWithRedisQueueLogsStartupWarningAndQueueFailedReportsNoStore()
    {
        var env = With(With(BaseSqliteEnv(), "QUEUE_CONNECTION", "redis"), "REDIS_CONNECTION", "localhost:6379");
        var options = ApplicationOptions.FromEnvironment(env);
        var logs = new List<string>();
        var services = new ServiceCollection();
        services.AddSingleton(options);
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton(new JobRegistry());
        services.AddSingleton<ILogger<QueueManager>>(new WarningCaptureLogger(logs.Add));
        services.AddSingleton(new QueueConnection("redis", new NullQueueDriver()));
        var providerModule = new QueueServiceProvider();
        providerModule.Register(services);

        var provider = services.BuildServiceProvider();
        await using var lifetime = provider.ConfigureAwait(false);
        await providerModule.BootAsync(provider, Token);

        Assert.Contains(logs, message => message.Contains("No failed-job store is configured", StringComparison.Ordinal));

        var queue = provider.GetRequiredService<QueueManager>();
        using var output = new StringWriter();
        Assert.Equal(0, await JobCommands.FailedAsync(queue, output, Token));
        Assert.Equal("No failed-job store is configured.", output.ToString().Trim());
    }

    private static DatabaseConnection CreateFileDb(string path)
    {
        var driver = new SqliteDatabaseDriver();
        var options = new DatabaseConnectionOptions("default", "sqlite", "", 0, path, "", new Larasharp.Framework.Support.Secret(""));
        var source = (SqliteDataSource)driver.CreateDataSource(options);
        source.EnsureDatabaseFileExists();
        return new DatabaseConnection("default", driver, source);
    }

    private sealed class WarningCaptureLogger(Action<string> capture) : ILogger<QueueManager>
    {
        IDisposable? ILogger.BeginScope<TState>(TState state) => null;
        bool ILogger.IsEnabled(LogLevel logLevel) => logLevel >= LogLevel.Warning;
        void ILogger.Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (logLevel >= LogLevel.Warning)
                capture(formatter(state, exception));
        }
    }

    [Fact]
    public async Task SqlSchemaVerifierValidatesSqliteTableColumnsAndRejectsOpaqueExpressions()
    {
        var db = CreateInMemoryDb();
        await using var lifetime = db.ConfigureAwait(false);

        await db.ExecuteAsync(SqlQuery.Raw("""
            CREATE TABLE schema_users (
                id INTEGER PRIMARY KEY NOT NULL,
                age INTEGER NOT NULL,
                active INTEGER NOT NULL,
                external_id TEXT NOT NULL,
                email TEXT NOT NULL,
                bio TEXT,
                score REAL NOT NULL,
                avatar BLOB NOT NULL
            );
            """), Token);

        var schema = await SqlSchemaVerifier.VerifyAsync<UserSchemaRow>(
            db, SqlQuery.Raw("SELECT id, age, active, external_id, email, bio, score, avatar FROM schema_users"), Token);
        Assert.Equal(8, schema.Count);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            SqlSchemaVerifier.VerifyAsync<NonNullableBioRow>(db, SqlQuery.Raw("SELECT id, bio FROM schema_users"), Token));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            SqlSchemaVerifier.VerifyAsync<WrongTypeRow>(db, SqlQuery.Raw("SELECT email FROM schema_users"), Token));

        await Assert.ThrowsAsync<NotSupportedException>(() =>
            SqlSchemaVerifier.VerifyAsync(db, SqlQuery.Raw("SELECT 1 + 1 AS total"), [("total", typeof(int))], Token));
    }

    private static DatabaseConnection CreateInMemoryDb()
    {
        var driver = new SqliteDatabaseDriver();
        var options = new DatabaseConnectionOptions("default", "sqlite", "", 0, ":memory:", "", new Larasharp.Framework.Support.Secret(""));
        return new DatabaseConnection("default", driver, driver.CreateDataSource(options));
    }

    [Fact]
    public async Task HealthCheckAndCliDatabaseCommandsWorkWithSqlite()
    {
        using var workspace = new TempWorkspace();
        var migrationsDir = Path.Combine(workspace.Root, "database", "migrations", "sqlite");
        Directory.CreateDirectory(migrationsDir);
        await File.WriteAllTextAsync(Path.Combine(migrationsDir, "20260101000000_items.sql"), """
            -- +migrate Up
            CREATE TABLE items (id INTEGER PRIMARY KEY, name TEXT NOT NULL);

            -- +migrate Down
            DROP TABLE items;
            """, Token);

        workspace.WriteOwnerOnly(".env", string.Join('\n', BaseSqliteEnv().Select(pair => $"{pair.Key}={pair.Value}")) + "\n");

        var definition = Application.Configure();
        var kernel = definition.CreateConsole(workspace.Root);
        using var output = new StringWriter();
        using var error = new StringWriter();
        Assert.Equal(0, await kernel.RunAsync(["migrate"], output, error));
        Assert.Contains("20260101000000_items.sql 1", output.ToString(), StringComparison.Ordinal);
        Assert.True(File.Exists(Path.Combine(workspace.Root, "database", "app.sqlite")));

        // Health check executes SELECT 1 on SQLite cleanly.
        var prodOptions = ApplicationOptions.FromEnvironment(With(BaseSqliteEnv(), "APP_ENV", "production")
            .Concat([new KeyValuePair<string, string>("DB_DATABASE", Path.Combine(workspace.Root, "database", "app.sqlite"))])
            .GroupBy(pair => pair.Key, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Last().Value, StringComparer.Ordinal));
        var services = new ServiceCollection();
        services.AddLogging();
        new DatabaseServiceProvider(prodOptions).Register(services);
        new SqliteDatabaseServiceProvider().Register(services);
        var provider = services.BuildServiceProvider();
        await using var providerLifetime = provider.ConfigureAwait(false);
        var health = provider.GetRequiredService<HealthCheckService>();
        var report = await health.CheckHealthAsync(Token);
        Assert.Equal(HealthStatus.Healthy, report.Status);
    }

    private static Dictionary<string, string> BaseSqliteEnv() => new(StringComparer.Ordinal)
    {
        ["APP_ENV"] = "local",
        ["APP_NAME"] = "SqliteApp",
        ["DB_CONNECTION"] = "sqlite",
        ["DB_DATABASE"] = "database/app.sqlite",
        ["DB_FOREIGN_KEYS"] = "true",
        ["DB_BUSY_TIMEOUT"] = "5000",
        ["DB_JOURNAL_MODE"] = "wal",
        ["DB_SYNCHRONOUS"] = "normal",
        ["QUEUE_CONNECTION"] = "sync",
        ["CACHE_STORE"] = "array",
        ["FILESYSTEM_DISK"] = "local",
        ["FILESYSTEM_URL"] = "https://localhost/files/",
        ["FILESYSTEM_KEY"] = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef",
        ["LOG_CHANNEL"] = "null",
        ["LOG_STACK"] = "daily",
        ["LOG_LEVEL"] = "info",
        ["LOG_DAILY_DAYS"] = "14",
        ["MAIL_MAILER"] = "log",
        ["RATE_LIMIT_PER_MINUTE"] = "60",
        ["OTEL_ENABLED"] = "false",
        ["OTEL_EXPORTER_OTLP_ENDPOINT"] = "http://localhost:4317",
    };

    private static Dictionary<string, string> With(Dictionary<string, string> source, string key, string value)
    {
        var copy = new Dictionary<string, string>(source, StringComparer.Ordinal) { [key] = value };
        return copy;
    }
}
