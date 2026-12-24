using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Database.Parsing;
using Larasharp.Framework.Database.Targets;
using Larasharp.Tests.Support.Database;
using System.Collections.Frozen;
using System.Data.Common;
using Xunit;

namespace Larasharp.Tests.Integration.Database;

[Trait("Category", "Integration")]
public sealed class SqlTranslationMatrixAndGeneratorTests
{
    private sealed record TypeSpec(string Key, string SqlType, string ColumnName, string SampleLiteral, string AltLiteral);

    private static readonly TypeSpec[] MatrixTypes =
    [
        new("int", "integer", "c_int", "5", "10"),
        new("big", "bigint", "c_big", "500", "600"),
        new("dbl", "double precision", "c_dbl", "2.5::double precision", "7.5::double precision"),
        new("bool", "boolean", "c_bool", "true", "false"),
        new("txt", "text collate \"C\"", "c_txt", "'alpha'", "'beta'"),
        new("uuid", "uuid", "c_uuid", "'aaaaaaaa-bbbb-4ccc-8ddd-eeeeeeeeeeee'", "'11111111-2222-4333-8444-555555555555'"),
        new("date", "date", "c_date", "'2026-01-31'", "'2026-02-01'"),
        new("time", "time", "c_time", "'09:30:00'", "'14:15:00'"),
        new("ts", "timestamp", "c_ts", "'2026-01-31T00:00:00'", "'2026-02-01T12:00:00'"),
        new("tz", "timestamptz", "c_tz", "'2026-01-31T00:00:00Z'", "'2026-02-01T12:00:00Z'"),
    ];

    private const string BaseSchemaSql = """
        create table t (
            id int primary key,
            c_int integer,
            c_big bigint,
            c_dbl double precision,
            c_bool boolean,
            c_txt text collate "C",
            c_uuid uuid,
            c_date date,
            c_time time,
            c_ts timestamp,
            c_tz timestamptz
        );
        insert into t values (
            1,
            5,
            500,
            2.5,
            true,
            'alpha',
            'aaaaaaaa-bbbb-4ccc-8ddd-eeeeeeeeeeee',
            '2026-01-31',
            '09:30:00',
            '2026-01-31T00:00:00',
            '2026-01-31T00:00:00Z'
        ), (
            2,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null
        );
        """;

    [Fact(SkipUnless = nameof(DatabaseTests.Configured), SkipType = typeof(DatabaseTests), Skip = "Set TEST_DATABASE_URL to a disposable PostgreSQL server.")]
    public Task BoundValueMatrixMatchesPostgresOrIsDocumented() =>
        TemplateDatabase.RunAsync(
            Environment.GetEnvironmentVariable("TEST_DATABASE_URL")!,
            async pgConnString =>
            {
                var ct = TestContext.Current.CancellationToken;
                var pgDriver = new PostgresDatabaseDriver();
                var sqliteDriver = new SqliteDatabaseDriver();
                var sqlitePath = Path.Combine(Path.GetTempPath(), $"larasharp-bind-{Guid.NewGuid():N}.sqlite");
                await File.WriteAllBytesAsync(sqlitePath, [], ct).ConfigureAwait(false);
                try
                {
                    await RunBoundMatrixAsync(pgDriver, pgConnString, sqliteDriver, sqlitePath, ct).ConfigureAwait(false);
                }
                finally
                {
                    if (File.Exists(sqlitePath))
                        File.Delete(sqlitePath);
                }
            },
            TestContext.Current.CancellationToken);

    [Fact(SkipUnless = nameof(DatabaseTests.Configured), SkipType = typeof(DatabaseTests), Skip = "Set TEST_DATABASE_URL to a disposable PostgreSQL server.")]
    public Task SystematicTypePairConstructGeneratorMatchesPostgresOrRefuses() =>
        TemplateDatabase.RunAsync(
            Environment.GetEnvironmentVariable("TEST_DATABASE_URL")!,
            async pgConnString =>
            {
                var ct = TestContext.Current.CancellationToken;
                var pgDriver = new PostgresDatabaseDriver();
                var sqliteDriver = new SqliteDatabaseDriver();
                var sqlitePath = Path.Combine(Path.GetTempPath(), $"larasharp-gen-{Guid.NewGuid():N}.sqlite");
                await File.WriteAllBytesAsync(sqlitePath, [], ct).ConfigureAwait(false);
                try
                {
                    await RunGeneratorAsync(pgDriver, pgConnString, sqliteDriver, sqlitePath, ct).ConfigureAwait(false);
                }
                finally
                {
                    if (File.Exists(sqlitePath))
                        File.Delete(sqlitePath);
                }
            },
            TestContext.Current.CancellationToken);

    private static async Task RunBoundMatrixAsync(
        PostgresDatabaseDriver pgDriver,
        string pgConnString,
        SqliteDatabaseDriver sqliteDriver,
        string sqlitePath,
        CancellationToken ct)
    {
        var schemaFile = ParseMigration("20260101000001_base.sql", BaseSchemaSql);
        var target = new SqliteTranslationTarget();
        var schemaOut = target.Translate(schemaFile);
        Assert.True(schemaOut.Succeeded, string.Join('\n', schemaOut.Diagnostics.Select(static d => d.Format())));

        var pgSource = pgDriver.CreateDataSource(DatabaseConnectionOptions.FromConnectionString("default", "pgsql", pgConnString));
        var sqSource = sqliteDriver.CreateDataSource(DatabaseConnectionOptions.FromConnectionString("default", "sqlite", $"Data Source={sqlitePath}"));
        await using (pgSource.ConfigureAwait(false))
        await using (sqSource.ConfigureAwait(false))
        {
            var pgConn = await pgSource.OpenConnectionAsync(ct).ConfigureAwait(false);
            var sqConn = await sqSource.OpenConnectionAsync(ct).ConfigureAwait(false);
            await using (pgConn.ConfigureAwait(false))
            await using (sqConn.ConfigureAwait(false))
            {
                await ExecuteRawAsync(pgConn, "DROP SCHEMA public CASCADE; CREATE SCHEMA public;", ct).ConfigureAwait(false);
                await ExecuteRawAsync(pgConn, BaseSchemaSql, ct).ConfigureAwait(false);
                await ExecuteRawAsync(sqConn, "PRAGMA foreign_keys = ON;", ct).ConfigureAwait(false);
                await ExecuteRawAsync(sqConn, schemaOut.RenderedBody!, ct).ConfigureAwait(false);

                (string Label, object Value)[] clrValues =
                [
                    ("int", 5),
                    ("long", 5000000000L),
                    ("double", 2.5d),
                    ("decimal", 5m),
                    ("bool", true),
                    ("string", "alpha"),
                    ("Guid", Guid.Parse("aaaaaaaa-bbbb-4ccc-8ddd-eeeeeeeeeeee")),
                    ("DateOnly", new DateOnly(2026, 1, 31)),
                    ("TimeOnly", new TimeOnly(9, 30, 0)),
                    ("TimeSpan", new TimeSpan(9, 30, 0)),
                    ("DateTimeUtc", new DateTime(2026, 1, 31, 0, 0, 0, DateTimeKind.Utc)),
                    ("DateTimeUnspec", new DateTime(2026, 1, 31, 0, 0, 0, DateTimeKind.Unspecified)),
                    ("DateTimeUtcMidday", new DateTime(2026, 1, 31, 10, 0, 0, DateTimeKind.Utc).AddTicks(1234560)),
                    ("DateTimeUnspecMidday", new DateTime(2026, 1, 31, 10, 0, 0, DateTimeKind.Unspecified).AddTicks(1234560)),
                    ("DateTimeOffset", new DateTimeOffset(2026, 1, 31, 0, 0, 0, TimeSpan.Zero)),
                ];

                var nextId = 100;
                foreach (var (clrLabel, clrVal) in clrValues)
                {
                    foreach (var col in MatrixTypes)
                    {
                        if (IsDocumentedBoundMismatch(clrLabel, col.Key))
                            continue;

                        string[] queries =
                        [
                            $"select id from t where {col.ColumnName} = @p order by id asc;",
                            $"select id from t where {col.ColumnName} < @p order by id asc;",
                            $"select id from t where @p < {col.ColumnName} order by id asc;",
                            $"select id from t where {col.ColumnName} in (@p) order by id asc;",
                        ];

                        foreach (var q in queries)
                        {
                            var qOut = target.TranslateAll([schemaFile, ParseQuery("q.sql", q)])[1];
                            Assert.True(qOut.Succeeded, $"[{clrLabel} vs {col.Key}] {q}");
                            await AssertSameOrBothErrorAsync(
                                $"{clrLabel} vs {col.Key}: {q}",
                                pgConn, pgDriver, q,
                                sqConn, sqliteDriver, qOut.RenderedBody!,
                                [("p", clrVal)],
                                transactionalRollback: false,
                                ct).ConfigureAwait(false);
                        }

                        if (IsDocumentedBoundInsertMismatch(clrLabel, col.Key))
                            continue;

                        var rowId = nextId++;
                        var insertSql = $"insert into t (id, {col.ColumnName}) values ({rowId}, @p);";
                        var insOut = target.TranslateAll([schemaFile, ParseQuery("ins.sql", insertSql)])[1];
                        Assert.True(insOut.Succeeded, $"[{clrLabel} insert {col.Key}]");
                        await AssertInsertAndReadMatchAsync(
                            $"{clrLabel} insert+read {col.Key}",
                            pgConn, pgDriver, insertSql,
                            sqConn, sqliteDriver, insOut.RenderedBody!,
                            $"select {col.ColumnName} from t where id = {rowId};",
                            ("p", clrVal),
                            ct).ConfigureAwait(false);
                    }
                }
            }
        }
    }

    private static readonly FrozenDictionary<string, FrozenSet<string>> AllowedBoundClrTypes =
        new Dictionary<string, FrozenSet<string>>(StringComparer.Ordinal)
        {
            ["txt"] = new[] { "string" }.ToFrozenSet(StringComparer.Ordinal),
            ["int"] = new[] { "int", "long", "double", "decimal" }.ToFrozenSet(StringComparer.Ordinal),
            ["big"] = new[] { "int", "long", "double", "decimal" }.ToFrozenSet(StringComparer.Ordinal),
            ["dbl"] = new[] { "int", "long", "double", "decimal" }.ToFrozenSet(StringComparer.Ordinal),
            ["bool"] = new[] { "bool" }.ToFrozenSet(StringComparer.Ordinal),
            ["uuid"] = new[] { "Guid" }.ToFrozenSet(StringComparer.Ordinal),
            ["date"] = new[] { "DateOnly", "DateTimeUtc", "DateTimeUnspec", "DateTimeUtcMidday", "DateTimeUnspecMidday", "DateTimeOffset" }.ToFrozenSet(StringComparer.Ordinal),
            ["time"] = new[] { "TimeOnly", "TimeSpan" }.ToFrozenSet(StringComparer.Ordinal),
            ["ts"] = new[] { "DateOnly", "DateTimeUtc", "DateTimeUnspec", "DateTimeUtcMidday", "DateTimeUnspecMidday", "DateTimeOffset" }.ToFrozenSet(StringComparer.Ordinal),
            ["tz"] = new[] { "DateOnly", "DateTimeUtc", "DateTimeUnspec", "DateTimeUtcMidday", "DateTimeUnspecMidday", "DateTimeOffset" }.ToFrozenSet(StringComparer.Ordinal),
        }.ToFrozenDictionary(StringComparer.Ordinal);

    private static bool IsDocumentedBoundInsertMismatch(string clrLabel, string colKey) =>
        (colKey is "int" or "big") && clrLabel == "double";

    private static bool IsDocumentedBoundMismatch(string clrLabel, string colKey) =>
        !AllowedBoundClrTypes[colKey].Contains(clrLabel);

    private static async Task RunGeneratorAsync(
        PostgresDatabaseDriver pgDriver,
        string pgConnString,
        SqliteDatabaseDriver sqliteDriver,
        string sqlitePath,
        CancellationToken ct)
    {
        var schemaFile = ParseMigration("20260101000001_base.sql", BaseSchemaSql);
        var target = new SqliteTranslationTarget();
        var schemaOut = target.Translate(schemaFile);
        Assert.True(schemaOut.Succeeded);

        var pgSource = pgDriver.CreateDataSource(DatabaseConnectionOptions.FromConnectionString("default", "pgsql", pgConnString));
        var sqSource = sqliteDriver.CreateDataSource(DatabaseConnectionOptions.FromConnectionString("default", "sqlite", $"Data Source={sqlitePath}"));
        await using (pgSource.ConfigureAwait(false))
        await using (sqSource.ConfigureAwait(false))
        {
            var pgConn = await pgSource.OpenConnectionAsync(ct).ConfigureAwait(false);
            var sqConn = await sqSource.OpenConnectionAsync(ct).ConfigureAwait(false);
            await using (pgConn.ConfigureAwait(false))
            await using (sqConn.ConfigureAwait(false))
            {
                await ExecuteRawAsync(pgConn, "DROP SCHEMA public CASCADE; CREATE SCHEMA public;", ct).ConfigureAwait(false);
                await ExecuteRawAsync(pgConn, BaseSchemaSql, ct).ConfigureAwait(false);
                await ExecuteRawAsync(sqConn, "PRAGMA foreign_keys = ON;", ct).ConfigureAwait(false);
                await ExecuteRawAsync(sqConn, schemaOut.RenderedBody!, ct).ConfigureAwait(false);

                var generated = BuildGeneratedStatements();
                var sameCount = 0;
                var refusedPgRejected = 0;
                var refusedPgAccepted = new List<string>();
                var unlistedAcceptedRefusals = new List<string>();

                foreach (var (name, sql, isMigration, mutates) in generated)
                {
                    var secondFile = isMigration
                        ? ParseMigration("20260101000002_gen.sql", sql)
                        : ParseQuery("gen.sql", sql);
                    var outputs = target.TranslateAll([schemaFile, secondFile]);
                    if (!outputs[1].Succeeded)
                    {
                        var pgProbe = await ExecuteInRollbackAsync(pgConn, pgDriver, sql, null, ct).ConfigureAwait(false);
                        if (pgProbe.Error is not null)
                        {
                            refusedPgRejected++;
                        }
                        else
                        {
                            refusedPgAccepted.Add(name);
                            if (ClassifyAcceptedByPostgresRefusal(name) is null)
                                unlistedAcceptedRefusals.Add($"{name}: {sql}");
                        }
                        continue;
                    }

                    var sqliteSql = StripDirectives(outputs[1].RenderedBody!);
                    await AssertSameOrBothErrorAsync(
                        name,
                        pgConn, pgDriver, sql,
                        sqConn, sqliteDriver, sqliteSql,
                        null,
                        transactionalRollback: mutates,
                        ct).ConfigureAwait(false);
                    sameCount++;
                }

                Console.WriteLine($"[SQL-TRANSLATION-GENERATOR] Total={generated.Count} Same={sameCount} Refused={refusedPgRejected + refusedPgAccepted.Count} (PgRejected={refusedPgRejected}, PgAcceptedListed={refusedPgAccepted.Count})");
                Assert.True(unlistedAcceptedRefusals.Count == 0,
                    $"Unlisted refusals of PostgreSQL-accepted statements ({unlistedAcceptedRefusals.Count}):\n" + string.Join('\n', unlistedAcceptedRefusals));
                Assert.True(sameCount > 50, $"Expected >50 Same generated cases, got {sameCount}.");
                Assert.True(refusedPgRejected + refusedPgAccepted.Count > 50, "Expected >50 Refused generated cases.");
            }
        }
    }

    private static string? ClassifyAcceptedByPostgresRefusal(string caseName)
    {
        if (caseName.StartsWith("alter_type_", StringComparison.Ordinal))
            return "ALTER COLUMN TYPE only allows integer widening and text/varchar widening because SQLite rebuilds copy column values without type conversion.";
        if (caseName.StartsWith("cast_", StringComparison.Ordinal))
            return ClassifyAcceptedCastRefusal(caseName);
        if (caseName.StartsWith("insert_", StringComparison.Ordinal) || caseName.StartsWith("update_", StringComparison.Ordinal)
            || caseName.StartsWith("upsert_", StringComparison.Ordinal) || caseName.StartsWith("default_", StringComparison.Ordinal))
            return ClassifyAcceptedAssignmentRefusal(caseName);
        return null;
    }

    private static readonly FrozenSet<string> AcceptedTextFormatCastRefusals =
        new[] { "cast_dbl_vs_txt", "cast_date_vs_txt", "cast_time_vs_txt", "cast_ts_vs_txt", "cast_tz_vs_txt" }.ToFrozenSet(StringComparer.Ordinal);

    private static readonly FrozenSet<string> AcceptedTimeExtractCastRefusals =
        new[] { "cast_ts_vs_time", "cast_tz_vs_time" }.ToFrozenSet(StringComparer.Ordinal);

    private static string? ClassifyAcceptedCastRefusal(string caseName)
    {
        if (AcceptedTextFormatCastRefusals.Contains(caseName))
            return "Text formatting of double/date/time/timestamp/timestamptz differs between PostgreSQL and SQLite.";
        if (AcceptedTimeExtractCastRefusals.Contains(caseName))
            return "Extracting time from timestamp/timestamptz is not in the supported cast table.";
        if (caseName.StartsWith("cast_txt_vs_", StringComparison.Ordinal))
            return "Runtime text-to-typed parsing differs between PostgreSQL and SQLite.";
        return null;
    }

    private static string? ClassifyAcceptedAssignmentRefusal(string caseName)
    {
        if (caseName.EndsWith("_vs_dbl", StringComparison.Ordinal) && caseName.Contains("_txt_", StringComparison.Ordinal))
            return "Formatting double precision to text differs between PostgreSQL and SQLite.";
        if (caseName.Contains("_txt_vs_date", StringComparison.Ordinal) || caseName.Contains("_txt_vs_time", StringComparison.Ordinal)
            || caseName.Contains("_txt_vs_ts", StringComparison.Ordinal) || caseName.Contains("_txt_vs_tz", StringComparison.Ordinal))
            return "Formatting date/time/timestamp/timestamptz to text differs between PostgreSQL and SQLite.";
        if (caseName.Contains("_time_vs_ts", StringComparison.Ordinal) || caseName.Contains("_time_vs_tz", StringComparison.Ordinal))
            return "Extracting time from timestamp/timestamptz on assignment is not supported.";
        return null;
    }

    private static List<(string Name, string Sql, bool IsMigration, bool Mutates)> BuildGeneratedStatements()
    {
        var cases = new List<(string, string, bool, bool)>();
        foreach (var t1 in MatrixTypes)
        {
            // Single-type constructs: functions, untyped literal coercions
            cases.Add(($"fn_abs_{t1.Key}", $"select abs({t1.ColumnName}) from t where id = 1;", false, false));
            cases.Add(($"fn_length_{t1.Key}", $"select length({t1.ColumnName}) from t where id = 1;", false, false));
            cases.Add(($"fn_max_{t1.Key}", $"select max({t1.ColumnName}) from t;", false, false));
            cases.Add(($"lit_in_{t1.Key}", $"select id from t where {t1.SampleLiteral} in ({t1.ColumnName}) order by id asc;", false, false));
            cases.Add(($"lit_coalesce_{t1.Key}", $"select id, coalesce({t1.ColumnName}, {t1.AltLiteral}) from t order by id asc;", false, false));

            foreach (var t2 in MatrixTypes)
            {
                var p = $"{t1.Key}_vs_{t2.Key}";
                cases.Add(($"eq_{p}", $"select id from t where {t1.ColumnName} = {t2.ColumnName} order by id asc;", false, false));
                cases.Add(($"lt_{p}", $"select id from t where {t1.ColumnName} < {t2.ColumnName} order by id asc;", false, false));
                cases.Add(($"in_{p}", $"select id from t where {t1.ColumnName} in ({t2.ColumnName}) order by id asc;", false, false));
                cases.Add(($"between_{p}", $"select id from t where {t1.ColumnName} between {t2.ColumnName} and {t2.ColumnName} order by id asc;", false, false));
                cases.Add(($"coalesce_{p}", $"select id, coalesce({t1.ColumnName}, {t2.ColumnName}) from t order by id asc;", false, false));
                cases.Add(($"nullif_{p}", $"select id, nullif({t1.ColumnName}, {t2.ColumnName}) from t order by id asc;", false, false));
                cases.Add(($"case_{p}", $"select id, case when id = 1 then {t1.ColumnName} else {t2.ColumnName} end from t order by id asc;", false, false));
                cases.Add(($"greatest_{p}", $"select id, greatest({t1.ColumnName}, {t2.ColumnName}) from t order by id asc;", false, false));
                cases.Add(($"least_{p}", $"select id, least({t1.ColumnName}, {t2.ColumnName}) from t order by id asc;", false, false));
                cases.Add(($"lag_{p}", $"select id, lag({t1.ColumnName}, 1, {t2.ColumnName}) over (order by id) from t order by id asc;", false, false));
                cases.Add(($"union_{p}", $"select {t1.ColumnName} from t where id = 1 union all select {t2.ColumnName} from t where id = 1;", false, false));
                cases.Add(($"values_{p}", $"select * from (values ({t1.SampleLiteral}::{t1.SqlType}), ({t2.AltLiteral}::{t2.SqlType})) v;", false, false));
                cases.Add(($"insert_values_{p}", $"insert into t (id, {t1.ColumnName}) values (99, {t2.SampleLiteral}::{t2.SqlType});", false, true));
                cases.Add(($"insert_select_{p}", $"insert into t (id, {t1.ColumnName}) select 99, {t2.ColumnName} from t where id = 1;", false, true));
                cases.Add(($"update_set_{p}", $"update t set {t1.ColumnName} = {t2.ColumnName} where id = 1;", false, true));
                cases.Add(($"upsert_{p}", $"insert into t (id, {t1.ColumnName}) values (1, null) on conflict (id) do update set {t1.ColumnName} = t.{t2.ColumnName};", false, true));
                cases.Add(($"default_{p}", $"create table gen_def (id int primary key, v {t1.SqlType} default ({t2.SampleLiteral}::{t2.SqlType}));", true, true));
                cases.Add(($"cast_{p}", $"select ({t1.ColumnName})::{t2.SqlType} from t where id = 1;", false, false));
                cases.Add(($"alter_type_{p}", $"alter table t alter column {t1.ColumnName} type {t2.SqlType};", true, true));
            }
        }
        return cases;
    }

    private static async Task AssertInsertAndReadMatchAsync(
        string label,
        DbConnection pgConn,
        IDatabaseDriver pgDriver,
        string pgInsertSql,
        DbConnection sqConn,
        IDatabaseDriver sqDriver,
        string sqInsertSql,
        string readSql,
        (string Name, object? Value) param,
        CancellationToken ct)
    {
        var pgErr = await ExecuteInsertAsync(pgConn, pgDriver, pgInsertSql, [param], ct).ConfigureAwait(false);
        var sqErr = await ExecuteInsertAsync(sqConn, sqDriver, sqInsertSql, [param], ct).ConfigureAwait(false);
        if (pgErr is not null || sqErr is not null)
        {
            Assert.True(pgErr is not null && sqErr is not null,
                $"[{label}] Error mismatch!\nPG: {pgErr ?? "<none>"}\nSQLite: {sqErr ?? "<none>"}\nSQLite SQL: {sqInsertSql}");
            return;
        }
        var pgRows = await QueryRowsAsync(pgConn, pgDriver, readSql, null, ct).ConfigureAwait(false);
        var sqRows = await QueryRowsAsync(sqConn, sqDriver, readSql, null, ct).ConfigureAwait(false);
        Assert.True(pgRows.Rows.SequenceEqual(sqRows.Rows, StringComparer.Ordinal),
            $"[{label}] Read mismatch!\nPG: [{string.Join("; ", pgRows.Rows)}]\nSQLite: [{string.Join("; ", sqRows.Rows)}]");
    }

    private static async Task AssertSameOrBothErrorAsync(
        string label,
        DbConnection pgConn,
        IDatabaseDriver pgDriver,
        string pgSql,
        DbConnection sqConn,
        IDatabaseDriver sqDriver,
        string sqSql,
        (string Name, object? Value)[]? parameters,
        bool transactionalRollback,
        CancellationToken ct)
    {
        var pgRes = transactionalRollback
            ? await ExecuteInRollbackAsync(pgConn, pgDriver, pgSql, parameters, ct).ConfigureAwait(false)
            : await QueryRowsAsync(pgConn, pgDriver, pgSql, parameters, ct).ConfigureAwait(false);
        var sqRes = transactionalRollback
            ? await ExecuteInRollbackAsync(sqConn, sqDriver, sqSql, parameters, ct).ConfigureAwait(false)
            : await QueryRowsAsync(sqConn, sqDriver, sqSql, parameters, ct).ConfigureAwait(false);

        if (pgRes.Error is not null || sqRes.Error is not null)
        {
            Assert.True(pgRes.Error is not null && sqRes.Error is not null,
                $"[{label}] Error mismatch!\nPG error: {pgRes.Error ?? "<none>"}\nSQLite error: {sqRes.Error ?? "<none>"}\nPG SQL: {pgSql}\nSQLite SQL: {sqSql}");
            return;
        }

        Assert.True(pgRes.Columns.SequenceEqual(sqRes.Columns, StringComparer.Ordinal),
            $"[{label}] Column name mismatch!\nPG:     [{string.Join(", ", pgRes.Columns)}]\nSQLite: [{string.Join(", ", sqRes.Columns)}]\nPG SQL: {pgSql}\nSQLite SQL: {sqSql}");

        Assert.True(pgRes.Rows.SequenceEqual(sqRes.Rows, StringComparer.Ordinal),
            $"[{label}] Row mismatch!\nPG:     [{string.Join("; ", pgRes.Rows)}]\nSQLite: [{string.Join("; ", sqRes.Rows)}]\nPG SQL: {pgSql}\nSQLite SQL: {sqSql}");
    }

    private static async Task<(string[] Columns, string[] Rows, string? Error)> ExecuteInRollbackAsync(
        DbConnection conn,
        IDatabaseDriver driver,
        string sql,
        (string Name, object? Value)[]? parameters,
        CancellationToken ct)
    {
        var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using (tx.ConfigureAwait(false))
        {
            try
            {
                var res = await QueryRowsAsync(conn, driver, sql, parameters, ct, tx).ConfigureAwait(false);
                await tx.RollbackAsync(ct).ConfigureAwait(false);
                return res;
            }
            catch (DbException ex)
            {
                await tx.RollbackAsync(ct).ConfigureAwait(false);
                return ([], [], ex.Message);
            }
        }
    }

#pragma warning disable CA2100
    private static async Task<string?> ExecuteInsertAsync(
        DbConnection conn,
        IDatabaseDriver driver,
        string sql,
        (string Name, object? Value)[] parameters,
        CancellationToken ct)
    {
        var cmd = conn.CreateCommand();
        await using (cmd.ConfigureAwait(false))
        {
            cmd.CommandText = sql;
            SqlTranslationDifferentialTests.BindParameters(cmd, driver, parameters);
            try
            {
                await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
                return null;
            }
            catch (DbException ex)
            {
                return ex.Message;
            }
        }
    }

    private static async Task ExecuteRawAsync(DbConnection conn, string sql, CancellationToken ct)
    {
        var cmd = conn.CreateCommand();
        await using (cmd.ConfigureAwait(false))
        {
            cmd.CommandText = sql;
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
    }

    private static async Task<(string[] Columns, string[] Rows, string? Error)> QueryRowsAsync(
        DbConnection conn,
        IDatabaseDriver driver,
        string sql,
        (string Name, object? Value)[]? parameters,
        CancellationToken ct,
        DbTransaction? tx = null)
    {
        var cmd = conn.CreateCommand();
        await using (cmd.ConfigureAwait(false))
        {
            cmd.CommandText = sql;
            cmd.Transaction = tx;
            if (parameters is not null)
                SqlTranslationDifferentialTests.BindParameters(cmd, driver, parameters);

            try
            {
                var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
                await using (reader.ConfigureAwait(false))
                {
                    var (cols, rows) = await SqlTranslationDifferentialTests.ReadFormattedRowsAsync(reader, ct).ConfigureAwait(false);
                    return (cols, rows, null);
                }
            }
            catch (DbException ex)
            {
                return ([], [], ex.Message);
            }
        }
    }
#pragma warning restore CA2100

    private static string StripDirectives(string sql) =>
        string.Join('\n', sql.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Split('\n')
            .Where(static l => !l.TrimStart().StartsWith("-- +migrate", StringComparison.OrdinalIgnoreCase)));

    private static ParsedSqlFile ParseMigration(string name, string sql)
    {
        var (parsed, errors) = PostgresSourceParser.ParseFile($"database/migrations/pgsql/{name}", name, SqlFileKind.Migration, "pgsql", sql);
        Assert.Empty(errors);
        return parsed!;
    }

    private static ParsedSqlFile ParseQuery(string name, string sql)
    {
        var (parsed, errors) = PostgresSourceParser.ParseFile($"database/queries/pgsql/{name}", name, SqlFileKind.Query, "pgsql", sql);
        Assert.Empty(errors);
        return parsed!;
    }
}
