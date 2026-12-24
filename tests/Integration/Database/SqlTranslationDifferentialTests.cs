using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Database.Parsing;
using Larasharp.Framework.Database.Targets;
using Larasharp.Tests.Support.Database;
using System.Data.Common;
using System.Globalization;
using Xunit;

namespace Larasharp.Tests.Integration.Database;

[Trait("Category", "Integration")]
public sealed class SqlTranslationDifferentialTests
{
    private enum Outcome
    {
        Same,
        Refused,
    }

    private sealed record DiffCase(
        string Name,
        Outcome Expected,
        string[] Migrations,
        string? Query = null,
        string? VerifySql = null,
        (string Name, object? Value)[]? Parameters = null,
        SqliteTranslationOptions? Options = null,
        bool HandwrittenSecondMigration = false);

    [Fact(SkipUnless = nameof(DatabaseTests.Configured), SkipType = typeof(DatabaseTests), Skip = "Set TEST_DATABASE_URL to a disposable PostgreSQL server.")]
    public Task DifferentialProbeMatchesPostgresOrRefusesEveryKnownTrap() =>
        TemplateDatabase.RunAsync(
            Environment.GetEnvironmentVariable("TEST_DATABASE_URL")!,
            async pgConnString =>
            {
                var ct = TestContext.Current.CancellationToken;
                var cases = BuildCases();
                var pgDriver = new PostgresDatabaseDriver();
                var sqliteDriver = new SqliteDatabaseDriver();
                var pgOpts = DatabaseConnectionOptions.FromConnectionString("default", "pgsql", pgConnString);

                for (var i = 0; i < cases.Length; i++)
                    await RunCaseAsync(cases[i], i, pgDriver, pgOpts, sqliteDriver, ct).ConfigureAwait(false);
            },
            TestContext.Current.CancellationToken);

    private static async Task RunCaseAsync(
        DiffCase diffCase,
        int index,
        PostgresDatabaseDriver pgDriver,
        DatabaseConnectionOptions pgOpts,
        SqliteDatabaseDriver sqliteDriver,
        CancellationToken ct)
    {
        var files = ParseCaseFiles(diffCase);
        var target = new SqliteTranslationTarget(diffCase.Options);
        var outputs = target.TranslateAll(files);
        var allSucceeded = outputs.All(static o => o.Succeeded);

        if (!allSucceeded)
        {
            Assert.True(
                diffCase.Expected == Outcome.Refused,
                $"[{diffCase.Name}] Expected Same, but translation was refused:\n"
                + string.Join('\n', outputs.SelectMany(static o => o.Diagnostics).Select(static d => d.Format())));
            return;
        }

        Assert.True(
            diffCase.Expected == Outcome.Same,
            $"[{diffCase.Name}] Expected Refused, but translation succeeded:\n"
            + string.Join("\n---\n", outputs.Select(static o => o.RenderedBody)));

        var sqlitePath = Path.Combine(Path.GetTempPath(), $"larasharp-diff-{index}-{Guid.NewGuid():N}.sqlite");
        await File.WriteAllBytesAsync(sqlitePath, [], ct).ConfigureAwait(false);
        try
        {
            var pgScripts = diffCase.Query is not null
                ? [.. diffCase.Migrations, diffCase.Query]
                : diffCase.Migrations;
            var pgResult = await ExecuteOnDriverAsync(
                pgDriver, pgOpts, pgScripts,
                diffCase.Query is not null, diffCase.VerifySql, diffCase.Parameters, isPostgres: true, ct).ConfigureAwait(false);

            var sqliteOpts = DatabaseConnectionOptions.FromConnectionString("default", "sqlite", $"Data Source={sqlitePath}");
            var sqliteBodies = outputs.Select(static o => o.RenderedBody!).ToArray();
            var sqliteResult = await ExecuteOnDriverAsync(
                sqliteDriver, sqliteOpts, sqliteBodies,
                diffCase.Query is not null, diffCase.VerifySql, diffCase.Parameters, isPostgres: false, ct).ConfigureAwait(false);

            if (pgResult.Error is not null || sqliteResult.Error is not null)
            {
                Assert.True(
                    pgResult.Error is not null && sqliteResult.Error is not null,
                    $"[{diffCase.Name}] Error mismatch!\nPG error: {pgResult.Error ?? "<none>"}\nSQLite error: {sqliteResult.Error ?? "<none>"}\nSQLite SQL:\n{string.Join("\n---\n", sqliteBodies)}");
                return;
            }

            Assert.True(
                pgResult.Columns.SequenceEqual(sqliteResult.Columns, StringComparer.Ordinal),
                $"[{diffCase.Name}] Column name mismatch!\nPG:     [{string.Join(", ", pgResult.Columns)}]\nSQLite: [{string.Join(", ", sqliteResult.Columns)}]\nSQLite SQL:\n{string.Join("\n---\n", sqliteBodies)}");

            var pgRows = diffCase.Options?.AllowApproximateNumeric == true
                ? pgResult.Rows.Select(static r => r.Replace("dec:", "dbl:", StringComparison.Ordinal)).ToArray()
                : pgResult.Rows;

            Assert.True(
                pgRows.SequenceEqual(sqliteResult.Rows, StringComparer.Ordinal),
                $"[{diffCase.Name}] Row mismatch!\nPG:     [{string.Join("; ", pgResult.Rows)}]\nSQLite: [{string.Join("; ", sqliteResult.Rows)}]\nSQLite SQL:\n{string.Join("\n---\n", sqliteBodies)}");
        }
        finally
        {
            if (File.Exists(sqlitePath))
                File.Delete(sqlitePath);
        }
    }

    private static List<ParsedSqlFile> ParseCaseFiles(DiffCase diffCase)
    {
        var files = new List<ParsedSqlFile>();
        for (var i = 0; i < diffCase.Migrations.Length; i++)
        {
            var name = $"2026010100000{i + 1}_m{i + 1}.sql";
            var (parsed, errors) = PostgresSourceParser.ParseFile($"database/migrations/pgsql/{name}", name, SqlFileKind.Migration, "pgsql", diffCase.Migrations[i]);
            Assert.Empty(errors);
            files.Add(i == 1 && diffCase.HandwrittenSecondMigration ? parsed! with { IsHandwritten = true } : parsed!);
        }
        if (diffCase.Query is not null)
        {
            var (parsed, errors) = PostgresSourceParser.ParseFile("database/queries/pgsql/q.sql", "q.sql", SqlFileKind.Query, "pgsql", diffCase.Query);
            Assert.Empty(errors);
            files.Add(parsed!);
        }
        return files;
    }

    private static async Task<(string[] Columns, string[] Rows, string? Error)> ExecuteOnDriverAsync(
        IDatabaseDriver driver,
        DatabaseConnectionOptions opts,
        string[] scripts,
        bool lastIsQuery,
        string? verifySql,
        (string Name, object? Value)[]? parameters,
        bool isPostgres,
        CancellationToken ct)
    {
        var source = driver.CreateDataSource(opts);
        await using (source.ConfigureAwait(false))
        {
            var conn = await source.OpenConnectionAsync(ct).ConfigureAwait(false);
            await using (conn.ConfigureAwait(false))
            {
                await PrepareSessionAsync(conn, isPostgres, ct).ConfigureAwait(false);
                try
                {
                    var migrationCount = lastIsQuery ? scripts.Length - 1 : scripts.Length;
                    await RunMigrationsAsync(conn, scripts, migrationCount, isPostgres, ct).ConfigureAwait(false);
                    return await RunQueryAndVerifyAsync(conn, driver, scripts, lastIsQuery, verifySql, parameters, ct).ConfigureAwait(false);
                }
                catch (DbException ex)
                {
                    return ([], [], ex.Message);
                }
            }
        }
    }

    private static Task PrepareSessionAsync(DbConnection conn, bool isPostgres, CancellationToken ct) =>
        ExecuteRawAsync(conn, isPostgres ? "DROP SCHEMA public CASCADE; CREATE SCHEMA public;" : "PRAGMA foreign_keys = ON;", ct);

    private static async Task RunMigrationsAsync(DbConnection conn, string[] scripts, int count, bool isPostgres, CancellationToken ct)
    {
        for (var i = 0; i < count; i++)
        {
            var script = StripMigrationDirectives(scripts[i], out var withoutFk);
            if (!isPostgres && withoutFk)
                await ExecuteRawAsync(conn, "PRAGMA foreign_keys = OFF;", ct).ConfigureAwait(false);
            await ExecuteRawAsync(conn, script, ct).ConfigureAwait(false);
            if (!isPostgres && withoutFk)
                await ExecuteRawAsync(conn, "PRAGMA foreign_keys = ON;", ct).ConfigureAwait(false);
        }
    }

    private static async Task<(string[] Columns, string[] Rows, string? Error)> RunQueryAndVerifyAsync(
        DbConnection conn,
        IDatabaseDriver driver,
        string[] scripts,
        bool lastIsQuery,
        string? verifySql,
        (string Name, object? Value)[]? parameters,
        CancellationToken ct)
    {
        if (lastIsQuery)
        {
            var (cols, rows) = await QueryRowsAsync(conn, driver, scripts[^1], parameters, ct).ConfigureAwait(false);
            if (verifySql is null)
                return (cols, rows, null);
        }
        if (verifySql is not null)
        {
            var (vCols, vRows) = await QueryRowsAsync(conn, driver, verifySql, null, ct).ConfigureAwait(false);
            return (vCols, vRows, null);
        }
        return ([], [], null);
    }

#pragma warning disable CA2100
    private static async Task ExecuteRawAsync(DbConnection conn, string sql, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(sql))
            return;
        var cmd = conn.CreateCommand();
        await using (cmd.ConfigureAwait(false))
        {
            cmd.CommandText = sql;
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
    }

    private static async Task<(string[] Columns, string[] Rows)> QueryRowsAsync(
        DbConnection conn,
        IDatabaseDriver driver,
        string sql,
        (string Name, object? Value)[]? parameters,
        CancellationToken ct)
    {
        var cmd = conn.CreateCommand();
        await using (cmd.ConfigureAwait(false))
        {
            cmd.CommandText = sql;
            if (parameters is not null)
                BindParameters(cmd, driver, parameters);

            var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                return await ReadFormattedRowsAsync(reader, ct).ConfigureAwait(false);
            }
        }
    }
#pragma warning restore CA2100

    internal static void BindParameters(DbCommand cmd, IDatabaseDriver driver, (string Name, object? Value)[] parameters)
    {
        for (var i = 0; i < parameters.Length; i++)
        {
            var (name, value) = parameters[i];
            var p = cmd.CreateParameter();
            driver.BindParameter(p, i, value);
            p.ParameterName = name.Length > 0 && name[0] == '@' ? name : "@" + name;
            cmd.Parameters.Add(p);
        }
    }

    internal static async Task<(string[] Columns, string[] Rows)> ReadFormattedRowsAsync(DbDataReader reader, CancellationToken ct)
    {
        var columns = new string[reader.FieldCount];
        for (var i = 0; i < reader.FieldCount; i++)
            columns[i] = reader.GetName(i);

        var rows = new List<string>();
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            var cols = new string[reader.FieldCount];
            for (var i = 0; i < reader.FieldCount; i++)
                cols[i] = FormatCell(reader.GetValue(i));
            rows.Add(string.Join('|', cols));
        }
        return (columns, [.. rows]);
    }

    internal static string FormatCell(object value)
    {
        if (value is DBNull)
            return "<NULL>";
        if (value is bool b)
            return b ? "int:1" : "int:0";
        if (TryFormatNumericCell(value, out var numeric))
            return numeric;
        if (value is Guid g)
            return "str:" + g.ToString("D");
        if (value is byte[] bytes)
            return "blob:" + Convert.ToHexString(bytes);
        return "str:" + FormatTemporalOrFallback(value);
    }

    private static bool TryFormatNumericCell(object value, out string formatted)
    {
        formatted = value switch
        {
            decimal m => "dec:" + m.ToString("G29", CultureInfo.InvariantCulture),
            double d => "dbl:" + d.ToString("G15", CultureInfo.InvariantCulture),
            float f => "dbl:" + f.ToString("G7", CultureInfo.InvariantCulture),
            short or int or long => "int:" + Convert.ToInt64(value, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture),
            _ => string.Empty,
        };
        return formatted.Length > 0;
    }

    private static string FormatTemporalOrFallback(object value) =>
        value switch
        {
            DateOnly d => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            TimeOnly t => t.ToString("HH:mm:ss.fffffff", CultureInfo.InvariantCulture),
            TimeSpan ts => ts.ToString(@"hh\:mm\:ss\.fffffff", CultureInfo.InvariantCulture),
            DateTimeOffset dto => dto.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", CultureInfo.InvariantCulture),
            DateTime dt => dt.Kind == DateTimeKind.Utc
                ? dt.ToString("yyyy-MM-ddTHH:mm:ss.fffffffZ", CultureInfo.InvariantCulture)
                : dt.ToString("yyyy-MM-ddTHH:mm:ss.fffffff", CultureInfo.InvariantCulture),
            IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
            _ => value.ToString() ?? string.Empty,
        };

    private static string StripMigrationDirectives(string sql, out bool withoutForeignKeys)
    {
        withoutForeignKeys = false;
        var lines = sql.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var kept = new List<string>(lines.Length);
        foreach (var line in lines)
        {
            var trimmed = line.Trim();
            if (trimmed.Equals("-- +migrate WithoutForeignKeys", StringComparison.OrdinalIgnoreCase))
            {
                withoutForeignKeys = true;
                continue;
            }
            if (trimmed.Equals("-- +migrate Down", StringComparison.OrdinalIgnoreCase))
                break;
            if (trimmed.StartsWith("-- +migrate", StringComparison.OrdinalIgnoreCase))
                continue;
            kept.Add(line);
        }
        return string.Join('\n', kept);
    }

    private static DiffCase[] BuildCases()
    {
        var sampleGuid = Guid.Parse("aaaaaaaa-bbbb-4ccc-8ddd-eeeeeeeeeeee");
        var cutoffTs = new DateTimeOffset(2026, 1, 10, 0, 0, 0, TimeSpan.Zero);

        return
        [
            // Finding 1: Timestamps, dates, times literal conversion & now()::date
            new("F1_TimestamptzLiteralAndParamCompare", Outcome.Same,
                [
                    "create table t (id int primary key, ts timestamptz not null default '2026-01-01');",
                    "insert into t (id, ts) values (1, '2026-01-05'), (2, '2026-01-15T12:00:00Z');",
                    "insert into t (id) values (3);",
                ],
                "select id from t where ts < @p order by id asc;",
                Parameters: [("p", cutoffTs)]),

            new("F1_TimestamptzBetweenDateLiterals", Outcome.Same,
                [
                    "create table t (id int primary key, ts timestamptz not null);",
                    "insert into t (id, ts) values (1, '2026-01-31T00:00:00Z'), (2, '2026-01-31T12:00:00Z'), (3, '2026-02-02T00:00:00Z');",
                ],
                "select id from t where ts between '2026-01-31' and '2026-02-01' order by id asc;"),

            new("F1_NowCastToDateEqualsCurrentDate", Outcome.Same,
                ["create table t (id int primary key, d date not null default now());", "insert into t (id) values (1);"],
                "select d = current_date, now()::date = current_date from t;"),

            // Finding 2: Date arithmetic
            new("F2_DateMinusDate", Outcome.Same,
                [],
                "select '2026-01-05'::date - '2026-01-01'::date;"),

            new("F2_DatePlusInt", Outcome.Same,
                [],
                "select '2026-01-01'::date + 4, '2026-01-05'::date - 4;"),

            new("F2_DatePlusDayIntervalPreservesDate", Outcome.Same,
                [],
                "select '2026-01-31'::date + interval '2 days';"),

            new("F2_DatePlusMonthIntervalClampsEndOfMonth", Outcome.Same,
                [],
                "select '2026-01-31'::date + interval '1 month', '2024-02-29'::date + interval '1 year', '2026-03-31'::date - interval '1 month', '2026-01-31T14:30:45.123456'::timestamp + interval '1 month';"),

            new("F2_TimestampSubtractionRefused", Outcome.Refused,
                ["create table t (id int primary key, ts timestamptz not null);"],
                "select ts - now() from t;"),

            new("F2_SubMillisecondIntervalPreserved", Outcome.Same,
                [],
                "select '2026-01-01T00:00:00.123456Z'::timestamptz + interval '1 second';"),

            // Finding 3: UUID lowercase binding and literal normalization
            new("F3_UuidBoundParamMatchesLowercaseLiteral", Outcome.Same,
                ["create table t (id int primary key, u uuid not null);"],
                "insert into t (id, u) values (1, @u); select id from t where u = 'AAAAAAAA-BBBB-4CCC-8DDD-EEEEEEEEEEEE';",
                Parameters: [("u", sampleGuid)]),

            new("F3_UuidLiteralMatchesBoundParam", Outcome.Same,
                ["create table t (id int primary key, u uuid not null);", "insert into t (id, u) values (1, 'AAAAAAAA-BBBB-4CCC-8DDD-EEEEEEEEEEEE');"],
                "select id from t where u = @u;",
                Parameters: [("u", sampleGuid)]),

            // Finding 4: JSON extraction and equality
            new("F4_JsonExtractStringIntBoolNullAndDollarKey", Outcome.Same,
                [
                    "create table t (id int primary key, j jsonb not null);",
                    """insert into t (id, j) values (1, '{"a":1,"b":true,"c":false,"d":null,"$.a":"lit"}'), (2, '{"a":"1"}');""",
                ],
                """select id, j->>'a', j->>'b', j->>'c', j->>'d', j->>'$.a' from t where j->>'a' = '1' order by id asc;"""),

            new("F4_JsonbEqualityRefused", Outcome.Refused,
                ["create table t (id int primary key, j jsonb not null);"],
                """select id from t where j = '{"a":10}';"""),

            // Finding 5: ILIKE escape and non-ASCII refusal
            new("F5_IlikeWithBackslashEscape", Outcome.Same,
                ["create table t (id int primary key, s text not null);", "insert into t (id, s) values (1, 'Beta%'), (2, 'BetaX');"],
                @"select id from t where s ilike 'beta\%' order by id asc;"),

            new("F5_IlikeNonAsciiLiteralRefused", Outcome.Refused,
                ["create table t (id int primary key, s text not null);"],
                "select id from t where s ilike 'ÁLPHA%';"),

            new("F5_UpperNonAsciiLiteralRefused", Outcome.Refused,
                [],
                "select upper('é');"),

            // Finding 6: Casts
            new("F6_IntToBoolBoolToTextAndVarcharCast", Outcome.Same,
                ["create table t (id int primary key, n int not null, b boolean not null, s text not null);", "insert into t values (1, 2, true, 'Alpha'), (2, 0, false, 'Be');"],
                "select id, n::boolean, b::text, s::varchar(3) from t order by id asc;"),

            new("F6_DecimalToIntCastRefused", Outcome.Refused, [], "select 2.5::int;"),
            new("F6_HexByteaLiteralMatches", Outcome.Same, [], @"select '\xDEAD'::bytea;"),
            new("F6_EscapeByteaCastRefused", Outcome.Refused, [], "select 'abc'::bytea;"),
            new("F6_InvalidTextToIntCastRefused", Outcome.Refused, [], "select 'abc'::int;"),
            new("F6_InvalidTextToBoolCastRefused", Outcome.Refused, [], "select 'maybe'::boolean;"),

            // Finding 7: Numbers, functions, concat
            new("F7_DecimalModuloRefused", Outcome.Refused, [], "select 7.5 % 2;"),
            new("F7_DecimalArithmeticRefusedByDefault", Outcome.Refused, [], "select 0.1 + 0.2 = 0.3;"),
            new("F7_DecimalArithmeticAllowedWithOption", Outcome.Same, [], "select 1.5 + 2.5;",
                Options: new SqliteTranslationOptions { AllowApproximateNumeric = true }),
            new("F7_RoundRefused", Outcome.Refused, [], "select round(2.5::float8);"),
            new("F7_UpdateIntWithDecimalDivRefused", Outcome.Refused,
                ["create table a (id int primary key, n int not null);"],
                "update a set n = n / 2.0;"),
            new("F7_LeftNegativeRefused", Outcome.Refused, [], "select left('hello', -2);"),
            new("F7_SubstrNegativeRefused", Outcome.Refused, [], "select substr('hello', -2);"),
            new("F7_SubstringRegexRefused", Outcome.Refused, [], "select substring('foobar' from 'o.b');"),
            new("F7_ConcatWithBooleanRefused", Outcome.Refused,
                ["create table t (id int primary key, b boolean not null);"],
                "select 'a' || b from t;"),
            new("F7_ConcatFuncWithBooleanRefused", Outcome.Refused,
                ["create table t (id int primary key, b boolean not null);"],
                "select concat(b) from t;"),
            new("F7_LeftAndSubstrPositiveLiteral", Outcome.Same, [], "select left('hello', 3), substr('hello', 2, 3);"),

            // Finding 8: Text collation
            new("F8_OrderByTextWithoutCollateCRefused", Outcome.Refused,
                ["create table t (id int primary key, g text not null);"],
                "select id from t order by g asc;"),
            new("F8_TextRangeWithoutCollateCRefused", Outcome.Refused,
                ["create table t (id int primary key, g text not null);"],
                "select id from t where g < 'b';"),
            new("F8_GreatestTextWithoutCollateCRefused", Outcome.Refused,
                [],
                "select greatest('a', 'B');"),
            new("F8_OrderByTextWithCollateCMatches", Outcome.Same,
                ["create table t (id int primary key, g text collate \"C\" not null);", "insert into t values (1, 'B'), (2, 'a');"],
                "select g from t order by g asc;"),
            new("F8_OrderByTextWithOptionAllowed", Outcome.Same,
                ["create table t (id int primary key, g text not null);", "insert into t values (1, 'alpha'), (2, 'beta');"],
                "select g from t order by g asc;",
                Options: new SqliteTranslationOptions { AllowBinaryTextOrder = true }),

            // Finding 9: Query structure
            new("F9_NamedWindow", Outcome.Same,
                ["create table t (id int primary key, g int not null, n int not null);", "insert into t values (1, 1, 1), (2, 1, 2), (3, 2, 5);"],
                "select id, sum(n) over w from t window w as (partition by g) order by id asc;"),
            new("F9_ValuesWithOrderAndLimit", Outcome.Same,
                [],
                "values (1), (2), (3) order by 1 desc limit 1;"),
            new("F9_NestedSetOperations", Outcome.Same,
                [],
                "select 1 union all (select 1 except select 1);"),
            new("F9_CommaThenRightJoinRefused", Outcome.Refused,
                ["create table t (id int primary key);", "create table u (id int primary key);"],
                "select t.id from t, u right join t t2 on u.id = t2.id;"),

            // Finding 10: Table rebuilds
            new("F10_RebuildAfterHandwrittenMigrationRefused", Outcome.Refused,
                [
                    "create table a (id int primary key, name text);",
                    "alter table a add column secret text;",
                    "alter table a alter column name set not null;",
                ],
                HandwrittenSecondMigration: true),
            new("F10_CreateTableIfNotExistsDoesNotClobberCatalog", Outcome.Same,
                [
                    "create table a (id int primary key, name text);",
                    "create table if not exists a (id int primary key);",
                    "alter table a alter column name set not null;",
                ],
                "insert into a (id, name) values (1, 'ok'); select id, name from a;"),
            new("F10_AlterColumnTypeUsingRefused", Outcome.Refused,
                ["create table a (id int primary key, n text);", "alter table a alter column n type integer using length(n);"]),

            // Finding 11: Constraints, type checks, boolean literals, sqlite_sequence
            new("F11_TextPrimaryKeyRejectsNull", Outcome.Same,
                ["create table a (id text primary key);", "insert into a (id) values (null);"]),
            new("F11_BigintPrimaryKeyRejectsNull", Outcome.Same,
                ["create table a (id bigint primary key);", "insert into a (id) values (null);"]),
            new("F11_IdentitySequenceOptionsRefused", Outcome.Refused,
                ["create table a (id bigint generated by default as identity (start with 1000 increment by 5) primary key);"]),
            new("F11_GeneratedAlwaysExplicitIdRefused", Outcome.Refused,
                ["create table a (id bigint generated always as identity primary key);"],
                "insert into a (id) values (1);"),
            new("F11_FkMatchFullRefused", Outcome.Refused,
                ["create table p (a int, b int, primary key (a, b));", "create table c (a int, b int, foreign key (a, b) references p (a, b) match full);"]),
            new("F11_FkOnDeleteSetNullColsRefused", Outcome.Refused,
                ["create table p (a int, b int, primary key (a, b));", "create table c (a int, b int, foreign key (a, b) references p (a, b) on delete set null (b));"]),
            new("F11_IntegerColumnRejectsNonIntegerLiteral", Outcome.Refused,
                ["create table a (id int primary key, n int);", "insert into a (id, n) values (1, 'abc');"]),
            new("F11_IntegerColumnRejectsNonIntegerParam", Outcome.Same,
                ["create table a (id int primary key, n int);"],
                "insert into a (id, n) values (1, @v);",
                Parameters: [("v", "abc")]),
            new("F11_VarcharEnforcesMaxLength", Outcome.Refused,
                ["create table a (id int primary key, s varchar(3));", "insert into a (id, s) values (1, 'abcdef');"]),
            new("F11_VarcharParamEnforcesMaxLength", Outcome.Same,
                ["create table a (id int primary key, s varchar(3));"],
                "insert into a (id, s) values (1, @v);",
                Parameters: [("v", "abcdef")]),
            new("F11_SmallintEnforcesRange", Outcome.Same,
                ["create table a (id int primary key, n smallint);", "insert into a (id, n) values (1, 40000);"]),
            new("F11_BooleanStringLiteralDefaultAndInsert", Outcome.Same,
                [
                    "create table a (id int primary key, b boolean not null default 'false');",
                    "insert into a (id) values (1);",
                    "insert into a (id, b) values (2, 'true');",
                ],
                "select id, b from a where b = false or b = true order by id asc;"),
            new("F11_RebuildPreservesIdentitySequence", Outcome.Same,
                [
                    "create table a (id bigint generated by default as identity primary key, name text);",
                    "insert into a (name) values ('one'), ('two'), ('three');",
                    "delete from a where id = 3;",
                    "alter table a alter column name set not null;",
                    "insert into a (name) values ('four');",
                ],
                "select id, name from a order by id asc;"),

            // "Not silent" list
            new("NS_RenameColumnThenRebuildSucceeds", Outcome.Same,
                ["create table a (id int primary key, old_c text);", "alter table a rename column old_c to new_c;", "alter table a alter column new_c set not null;"],
                "insert into a (id, new_c) values (1, 'ok'); select id, new_c from a;"),
            new("NS_RebuildWithGeneratedColumnRefused", Outcome.Refused,
                ["create table a (id int primary key, x int, m int generated always as (x * 2) stored);", "alter table a alter column x set not null;"]),
            new("NS_RebuildUnderViewRefused", Outcome.Refused,
                ["create table p (id int primary key, name text);", "create view v as select id, name from p;", "alter table p alter column name set not null;"]),
            new("NS_DropUnknownConstraintRefused", Outcome.Refused,
                ["create table a (id int primary key, name text);", "alter table a drop constraint nonexistent_constraint;"]),
            new("NS_AddColumnIfNotExistsKnownTable", Outcome.Same,
                ["create table a (id int primary key);", "alter table a add column if not exists name text;", "alter table a add column if not exists name text;"],
                "insert into a (id, name) values (1, 'ok'); select id, name from a;"),
            new("NS_DropColumnIfExistsKnownTable", Outcome.Same,
                ["create table a (id int primary key, name text);", "alter table a drop column if exists name;", "alter table a drop column if exists name;"],
                "insert into a (id) values (1); select id from a;"),
            new("NS_TwoUnnamedIndexesOnSameTable", Outcome.Same,
                ["create table c (id int primary key, a int, b int);", "create index on c (a);", "create index on c (b);"],
                "select count(*) from c;"),
            new("NS_SetNotNullUnknownColumnRefused", Outcome.Refused,
                ["create table a (id int primary key);", "alter table a alter column missing set not null;"]),
            new("NS_SubqueryAliasColumnListRefused", Outcome.Refused,
                [],
                "select x from (select 1, 2) as q(x, y);"),
            new("NS_ParenthesizedJoin", Outcome.Same,
                ["create table a (id int primary key);", "create table b (id int primary key);", "create table c (id int primary key);", "insert into a values (1); insert into b values (1); insert into c values (1);"],
                "select a.id from a join (b join c on b.id = c.id) on a.id = b.id;"),
            new("NS_LimitNull", Outcome.Same,
                ["create table a (id int primary key);", "insert into a values (1), (2);"],
                "select id from a order by id asc limit null;"),
            new("NS_InsertSelectOnConflictWithoutWhere", Outcome.Same,
                ["create table a (id int primary key, v int);", "create table s (id int primary key, v int);", "insert into s values (1, 10);"],
                "insert into a (id, v) select id, v from s on conflict (id) do nothing;",
                VerifySql: "select id, v from a order by id asc;"),
            new("NS_ReturningWithTableAlias", Outcome.Same,
                ["create table a (id int primary key, v int);", "insert into a values (1, 10);"],
                "update a as x set v = 20 where x.id = 1 returning x.id, x.v;"),
            new("NS_DropMultipleTablesParentBeforeChild", Outcome.Same,
                ["create table p (id int primary key);", "create table c (id int primary key, p_id int references p(id));", "drop table p, c;"]),
            new("NS_NotValidForeignKeyRefused", Outcome.Refused,
                ["create table p (id int primary key);", "create table c (id int primary key, p_id int);", "alter table c add constraint fk_p foreign key (p_id) references p(id) not valid;"]),
            new("NS_UnnamedExpressionInViewUsesPostgresName", Outcome.Same,
                ["create table t (id int primary key);", "insert into t values (1), (2);", "create view v as select count(*) from t;"],
                "select count from v;"),

            // Round 3 / Review 2 regression cases (causes 1-15 and section C)
            new("R2_C1_BoundTimeOnlyAndTimeSpan", Outcome.Same,
                ["create table t (id int primary key, h time not null);", "insert into t values (1, '09:30:00'), (2, '14:15:00');"],
                "select id from t where h = @p or h = @q order by id asc;",
                Parameters: [("p", new TimeOnly(9, 30)), ("q", new TimeSpan(14, 15, 0))]),

            new("R2_C1_BoundDecimalAgainstIntCoalesce", Outcome.Same,
                ["create table t (id int primary key, n int);", "insert into t values (1, 5), (2, null), (3, 10);"],
                "select id from t where coalesce(n, 0) = @p order by id asc;",
                Parameters: [("p", 5m)]),

            new("R2_C1_BoundDateTimeAgainstDateAndTimestamptz", Outcome.Same,
                ["create table t (id int primary key, d date not null, ts timestamptz not null);", "insert into t values (1, '2026-01-31', '2026-01-31T00:00:00Z');"],
                "select id from t where d = @d and ts = @u;",
                Parameters: [("d", new DateTime(2026, 1, 31, 0, 0, 0, DateTimeKind.Unspecified)), ("u", new DateTime(2026, 1, 31, 0, 0, 0, DateTimeKind.Unspecified))]),

            new("R2_C2_StringLiteralCoercionInAllPositions", Outcome.Same,
                ["create table t (id int primary key, n int, b boolean);", "insert into t values (1, 5, null), (2, 10, true);"],
                "select id, coalesce(b, 'false'), case when id = 1 then b else 'false' end, greatest(n, '7'), lag(b, 1, 'false') over (order by id) from t where '5' in (n) or id = 2 order by id asc;"),

            new("R2_C3_UnionAllAndInsertSelectCoercion", Outcome.Same,
                ["create table a (id int primary key, ts timestamptz not null, b boolean not null);", "insert into a select 1, '2026-01-01', 'true';"],
                "select b from a union all select 'false';"),

            new("R2_C4_AssignmentsThroughConversionTable", Outcome.Same,
                ["create table t (id int primary key, s text default true, b boolean not null, tp timestamp not null, ts timestamptz not null, d date not null);", "insert into t (id, b, tp, ts, d) values (1, true, '2026-01-31T00:00:00', '2026-01-31T00:00:00Z', '2026-01-01');"],
                "update t set s = b, ts = tp, d = ts where id = 1; select id, s, ts = '2026-01-31', d from t;"),

            new("R2_C5_AlterColumnTypeNonWideningRefused", Outcome.Refused,
                ["create table t (id int primary key, b boolean);", "alter table t alter column b type text;"]),

            new("R2_C6_VarcharCastTruncatesIntAndBool", Outcome.Same,
                [],
                "select 12345::varchar(3), true::varchar(3);"),

            new("R2_C6_TimestampToTextCastRefused", Outcome.Refused,
                [],
                "select '2026-01-01'::timestamp::text;"),

            new("R2_C6_NumericScaleRefusedEvenWithOption", Outcome.Refused,
                [],
                "select 1.239::numeric(10, 2);",
                Options: new SqliteTranslationOptions { AllowApproximateNumeric = true }),

            new("R2_C7_CeilFloorSignDivisionAndNumericDiv", Outcome.Same,
                ["create table t (id int primary key, n int not null);", "insert into t values (1, 5);"],
                "select ceil(n) / 2, floor(n) / 2, sign(n) / 2, 5::numeric / 2 from t;",
                Options: new SqliteTranslationOptions { AllowApproximateNumeric = true }),

            new("R2_C7_SumBigintDivisionRefusedByDefault", Outcome.Refused,
                ["create table t (id int primary key, m bigint not null);"],
                "select sum(m) / 2 from t;"),

            new("R2_C7_BitShiftAndRealRefused", Outcome.Refused, [], "select 1 << 40;"),
            new("R2_C7_RealTypeRefused", Outcome.Refused, [], "select 0.1::real = 0.1::double precision;"),

            new("R2_C8_OrderByAliasBeforeColumnRefusedForText", Outcome.Refused,
                ["create table t (id int primary key, s text not null);"],
                "select s as id from t order by id;"),

            new("R2_C8_OrderByOrdinalWithStarRefused", Outcome.Refused,
                ["create table t (id int primary key, s text not null);"],
                "select *, s from t order by 2;"),

            new("R2_C9_IntervalArithmeticPreservesColumnMicroseconds", Outcome.Same,
                ["create table t (id int primary key, ts timestamptz not null);", "insert into t values (1, '2026-01-31T12:00:00.123456Z');"],
                "select ts + interval '1 second' from t;"),

            new("R2_C10_JsonDuplicateKeyRefused", Outcome.Refused, [], """select '{"a":1,"a":2}'::json->>'a';"""),
            new("R2_C10_JsonExponentRefused", Outcome.Refused, [], """select '{"a":1e2}'::jsonb->>'a';"""),

            new("R2_C11_UpdateFromReturningStarRefused", Outcome.Refused,
                ["create table p (id int primary key, v int);", "create table t (id int primary key, v int);"],
                "update p set v = t.v from t where p.id = t.id returning *;"),

            new("R2_C11_Time24AndNanRefused", Outcome.Refused, [], "select '24:00'::time;"),
            new("R2_C11_NanFloat8Refused", Outcome.Refused, [], "select 'nan'::float8;"),

            new("R2_C12_DropIndexedColumnAndTableConstraints", Outcome.Same,
                [
                    "create table a (id int primary key, n int, unique (n), check (n > 0));",
                    "create index a_n on a (n);",
                    "create index a_n_partial on a (id) where n > 0;",
                    "create index a_n_expr on a ((n + 1));",
                    "insert into a values (1, 10);",
                    "alter table a drop column n;",
                ],
                "select id from a;"),

            new("R2_C13_RenameParentColumnThenRebuildChild", Outcome.Same,
                [
                    "create table b (id int primary key);",
                    "create table a (id int primary key, b_id int references b (id));",
                    "insert into b values (1);",
                    "alter table b rename column id to pk;",
                    "alter table a alter column b_id set not null;",
                    "insert into a values (1, 1);",
                ],
                "select id, b_id from a;"),

            new("R2_C14_AddFkColumnWithNonNullDefault", Outcome.Same,
                [
                    "create table p (id int primary key);",
                    "create table c (id int primary key);",
                    "insert into p values (1); insert into c values (1);",
                    "alter table c add column p_id int default 1 references p (id);",
                ],
                "select id, p_id from c;"),

            new("R2_C15_InsertPartialColumnsAndUnionOnConflictAndSubqueryCount", Outcome.Same,
                [
                    "create table e (id int primary key, a int, b int default 9);",
                    "insert into e values (1, 2);",
                    "insert into e (id, a) select 2, 20 union select 3, 30 on conflict (id) do nothing;",
                ],
                "select count from (select count(*) from e) q;"),

            new("R2_C15_NonRecursiveCteShadowingTableRefused", Outcome.Refused,
                ["create table t (id int primary key);"],
                "with t as (select id from t) select id from t;"),

            new("R2_SecC_TypeErrorsRefused", Outcome.Refused,
                ["create table t (id int primary key, n int, b boolean);"],
                "select max(b), length(n), n like '5', n || n from t;"),

            // Round 4 reproductions: A1, A2, A3, B, C, mutations, typed IDs, exact decimal
            new("R4_A1_UpdateWithCorrelatedParentSelfSubquery", Outcome.Same,
                [
                    "create table o (id int primary key, parent int, total int not null);",
                    "insert into o values (1, null, 10), (2, 1, 20), (3, 2, 30), (4, 3, 40), (5, null, 5);",
                ],
                "update o set total = (select z.total from o z where z.id = o.parent) where parent is not null;",
                VerifySql: "select id, total from o order by id asc;"),

            new("R4_A1_UpdateWithCorrelatedMaxSelfSubquery", Outcome.Same,
                [
                    "create table o (id int primary key, uid int not null, total int not null);",
                    "insert into o values (1, 1, 10), (2, 1, 30), (3, 1, 20), (4, 2, 50), (5, 2, 5);",
                ],
                "update o set total = (select max(z.total) from o z where z.uid = o.uid and z.id <> o.id);",
                VerifySql: "select id, total from o order by id asc;"),

            new("R4_A1_UpdateWithSelfSubquerySnapshot", Outcome.Same,
                ["create table t (id int primary key, a int not null);", "insert into t values (1, 10), (2, 20), (3, 30);"],
                "update t set a = (select sum(a) from t) where id >= 2 returning id, a;",
                VerifySql: "select id, a from t order by id asc;"),

            new("R4_A1_UpdateWithSelfSubqueryThroughCte", Outcome.Same,
                ["create table t (id int primary key, a int not null);", "insert into t values (1, 10), (2, 20);"],
                "with totals as (select sum(a) as s from t) update t set a = (select s from totals) returning id, a;"),

            new("R4_A1_UpdateFromWithSelfSubqueryRefused", Outcome.Refused,
                ["create table t (id int primary key, a int);", "create table u (id int primary key, b int);"],
                "update t set a = (select sum(a) from t) from u where t.id = u.id;"),

            new("R4_A1_OnConflictSelfSubqueryRefused", Outcome.Refused,
                ["create table t (id int primary key, a int);"],
                "insert into t values (1, 10) on conflict (id) do update set a = (select sum(a) from t);"),

            new("R4_A2_PaymentsDueDateBeforeNonMidnightNow", Outcome.Same,
                [
                    "create table payments (id int primary key, due_date date not null);",
                    "insert into payments values (1, '2026-02-28'), (2, '2026-03-01'), (3, '2026-01-15'), (4, '2026-03-02');",
                ],
                "select id from payments where due_date < @now order by id asc;",
                Parameters: [("now", new DateTime(2026, 3, 1, 10, 0, 0, DateTimeKind.Utc))]),

            new("R4_A3_PaymentsPaidAtOnOrAfterDateOnly", Outcome.Same,
                [
                    "create table payments (id int primary key, paid_at timestamptz not null);",
                    "insert into payments values (1, '2026-02-01T00:00:00Z'), (2, '2026-01-31T23:59:59Z'), (3, '2026-01-15T12:00:00Z'), (4, '2026-02-02T08:00:00Z');",
                ],
                "select id from payments where paid_at >= @d order by id asc;",
                Parameters: [("d", new DateOnly(2026, 2, 1))]),

            new("R4_A2_DateComparedWithNonMidnightDateTime", Outcome.Same,
                ["create table t (id int primary key, d date not null);", "insert into t values (1, '2026-01-31'), (2, '2026-02-01');"],
                "select id from t where d < @p and @p > d order by id asc;",
                Parameters: [("p", new DateTime(2026, 1, 31, 10, 0, 0, DateTimeKind.Utc).AddTicks(1234560))]),

            new("R4_A2_DateOnlyInsertedIntoTimestamptzAndTimestamp", Outcome.Same,
                ["create table t (id int primary key, ts timestamp, tz timestamptz);"],
                "insert into t (id, ts, tz) values (1, @d, @d);",
                VerifySql: "select id, ts, tz from t;",
                Parameters: [("d", new DateOnly(2026, 1, 31))]),

            new("R4_A2_InvalidTextIntoNullableDateFailsOnBoth", Outcome.Same,
                ["create table t (id int primary key, d date);"],
                "insert into t (id, d) values (1, @p);",
                Parameters: [("p", "hello")]),

            new("R4_A3_CoalesceDateAndUntypedParamRefused", Outcome.Refused,
                ["create table t (id int primary key, d date);"],
                "select coalesce(d, @p) from t;"),

            new("R4_A3_CoalesceDateAndCastParamMatches", Outcome.Same,
                ["create table t (id int primary key, d date);", "insert into t values (1, null), (2, '2026-01-15');"],
                "select id, coalesce(d, cast(@p as date)) from t order by id asc;",
                Parameters: [("p", new DateOnly(2026, 1, 31))]),

            new("R4_B_MoreThanSixFractionDigitsRefused", Outcome.Refused, [], "select '2026-01-31T10:00:00.1234567Z'::timestamptz;"),
            new("R4_B_TimeWithoutDateToTimestamptzRefused", Outcome.Refused, [], "select '10:00'::timestamptz;"),
            new("R4_B_WhereOnNonBooleanRefused", Outcome.Refused, ["create table t (id int primary key, n int);"], "select id from t where n;"),
            new("R4_B_FilterWhereOnNonBooleanRefused", Outcome.Refused, ["create table t (id int primary key, n int);"], "select count(*) filter (where n) from t;"),
            new("R4_B_CaseOnlyDuplicateTableNamesRefused", Outcome.Refused, ["create table items (id int primary key);", "create table \"Items\" (id int primary key);"]),
            new("R4_B_DropReferencedTableRefused", Outcome.Refused, ["create table p (id int primary key);", "create table c (id int primary key, pid int references p(id));", "drop table p;"]),

            new("R4_C_VarcharTrailingSpacesTrimmedOnAssignment", Outcome.Same,
                ["create table t (id int primary key, s varchar(3));", "insert into t values (1, 'ab   ');"],
                "select id, s from t;"),

            new("R4_C_DoubleToIntBankersRounding", Outcome.Same,
                ["create table t (id int primary key, d double precision not null, n int);", "insert into t values (1, 0.5, null), (2, 1.5, null), (3, 2.5, null), (4, 3.5, null), (5, -1.5, null), (6, -2.5, null), (7, 2.4, null), (8, 2.6, null);"],
                "update t set n = d; select id, n, d::integer as rounded from t order by id asc;"),

            new("R4_C_UnnamedQuestionColumnAndExists", Outcome.Same,
                ["create table t (id int primary key);", "insert into t values (1);"],
                "select 1, 1 + 2, exists (select 1 from t);"),

            new("R4_Mutation_TimestamptzToDateLateUtcEvening", Outcome.Same,
                [],
                "select '2026-01-31T22:00:00Z'::timestamptz::date, '2026-01-31T02:00:00Z'::timestamptz::date;"),

            new("R4_Mutation_IntToDoubleExactType", Outcome.Same,
                ["create table t (id int primary key, n int not null);", "insert into t values (1, 5);"],
                "select n::double precision from t;"),

            new("R4_Driver_TypedIdUnwrappedRoundTrip", Outcome.Same,
                ["create table t (id int primary key, e uuid not null, u text not null);"],
                "insert into t (id, e, u) values (@id, @e, @u);",
                VerifySql: "select id, e, u from t;",
                Parameters:
                [
                    ("id", new Larasharp.Framework.Support.LegacyId<string>(7).Value),
                    ("e", Larasharp.Framework.Support.EntityId<string>.New().Value),
                    ("u", Larasharp.Framework.Support.UlidId<string>.New().Value),
                ]),

            // Round 5 Group A: = ANY(@ids), <> ALL(@ids), sum(bigint)
            new("R5_1_AnyIntArrayMatchesAndDuplicates", Outcome.Same,
                ["create table t (id int primary key, n int);", "insert into t values (1, 10), (2, 20), (3, null), (4, 10);"],
                "select id from t where n = any(@ids) order by id asc;",
                Parameters: [("ids", (int[])[10, 10, 30])]),

            new("R5_1_AnyEmptyArrayAndNullArray", Outcome.Same,
                ["create table t (id int primary key, n int);", "insert into t values (1, 10), (2, null);"],
                "select id from t where n = any(@empty) or n = any(@missing) order by id asc;",
                Parameters: [("empty", Array.Empty<int>()), ("missing", (int[]?)null)]),

            new("R5_1_AnyWithNullElement", Outcome.Same,
                ["create table t (id int primary key, n int);", "insert into t values (1, 10), (2, 20), (3, null);"],
                "select id from t where n = any(@ids) order by id asc;",
                Parameters: [("ids", new int?[] { 10, null })]),

            new("R5_1_AllNotEqualWithValuesEmptyNullAndNullElement", Outcome.Same,
                ["create table t (id int primary key, n int);", "insert into t values (1, 10), (2, 20), (3, null);"],
                "select id from t where n <> all(@ids) order by id asc;",
                Parameters: [("ids", (int[])[10, 10])]),

            new("R5_1_AllNotEqualEmptyArrayReturnsAllRows", Outcome.Same,
                ["create table t (id int primary key, n int);", "insert into t values (1, 10), (2, null);"],
                "select id from t where n <> all(@ids) order by id asc;",
                Parameters: [("ids", Array.Empty<int>())]),

            new("R5_1_AllNotEqualNullArrayReturnsNoRows", Outcome.Same,
                ["create table t (id int primary key, n int);", "insert into t values (1, 10), (2, null);"],
                "select id from t where n <> all(@ids) order by id asc;",
                Parameters: [("ids", (int[]?)null)]),

            new("R5_1_AllNotEqualWithNullElementReturnsNoRows", Outcome.Same,
                ["create table t (id int primary key, n int);", "insert into t values (1, 10), (2, 20), (3, null);"],
                "select id from t where n <> all(@ids) order by id asc;",
                Parameters: [("ids", new int?[] { 10, null })]),

            new("R5_1_AnyUuidAndStringListsInFilterAndJoinOn", Outcome.Same,
                [
                    "create table t (id int primary key, u uuid not null, tag text not null);",
                    "insert into t values (1, 'aaaaaaaa-bbbb-4ccc-8ddd-eeeeeeeeeeee', 'alpha'), (2, '11111111-2222-4333-8444-555555555555', 'beta');",
                ],
                "select count(*) filter (where tag = any(@tags)) as tagged from t where u = any(@uuids);",
                Parameters: [("tags", new List<string> { "alpha", "gamma" }), ("uuids", new[] { sampleGuid })]),

            new("R5_1_AnyInSelectListRefused", Outcome.Refused,
                ["create table t (id int primary key);"],
                "select id = any(@ids) from t;"),

            new("R5_2_SumBigintCoalesceCompareAndArithmetic", Outcome.Same,
                ["create table t (id int primary key, grp int not null, amt bigint not null);", "insert into t values (1, 1, 100), (2, 1, 250), (3, 2, 50);"],
                "select grp, coalesce(sum(amt), 0)::bigint as total, (sum(amt) + 10)::bigint as plus_ten from t group by grp having sum(amt) > 100 order by grp asc;"),

            new("R5_2_SumBigintEmptyTableCoalesceZero", Outcome.Same,
                ["create table t (id int primary key, amt bigint not null);"],
                "select coalesce(sum(amt), 0)::bigint as total from t;"),

            // Round 5 Group B: PostgreSQL default constraint/index names & ALTER IF [NOT] EXISTS
            new("R5_3_DropDefaultNamedConstraintsAndIndexes", Outcome.Same,
                [
                    "create table p (id int primary key);",
                    "create table t (id int primary key, email text unique, a int, b int, status text check (status <> ''), uid int references p (id), unique (a, b), check (a > 0), check (a > b), check (a + b > 0));",
                    "create index on t (a);",
                    "create index on t (a);",
                    "alter table t drop constraint t_email_key;",
                    "alter table t drop constraint t_a_b_key;",
                    "alter table t drop constraint t_status_check;",
                    "alter table t drop constraint t_a_check;",
                    "alter table t drop constraint t_check;",
                    "alter table t drop constraint t_check1;",
                    "alter table t drop constraint t_uid_fkey;",
                    "alter table t drop constraint t_pkey;",
                    "drop index t_a_idx;",
                    "drop index t_a_idx1;",
                ],
                "insert into t values (1, 'a', 0, 0, '', 999), (1, 'a', 0, 0, '', 999); select count(*) from t;"),

            new("R5_3_Drop63ByteTruncatedDefaultConstraintName", Outcome.Same,
                [
                    "create table very_long_table_name_for_truncation_check_1234567890 (id int primary key, very_long_column_name_for_truncation_check_1234567890 text unique);",
                    "alter table very_long_table_name_for_truncation_check_1234567890 drop constraint very_long_table_name_for_trun_very_long_column_name_for_tru_key;",
                ],
                "insert into very_long_table_name_for_truncation_check_1234567890 values (1, 'dup'), (2, 'dup'); select count(*) from very_long_table_name_for_truncation_check_1234567890;"),

            new("R5_4_DropConstraintIfExistsKnownTable", Outcome.Same,
                [
                    "create table t (id int primary key, email text unique);",
                    "alter table t drop constraint if exists t_email_key;",
                    "alter table t drop constraint if exists t_email_key;",
                ],
                "insert into t values (1, 'dup'), (2, 'dup'); select count(*) from t;"),

            new("R5_4_AddColumnIfNotExistsUnknownTableRefused", Outcome.Refused,
                ["alter table unknown_t add column if not exists name text;"]),

            new("R5_4_DropColumnIfExistsUnknownTableRefused", Outcome.Refused,
                ["alter table unknown_t drop column if exists name;"]),

            new("R5_4_DropConstraintIfExistsUnknownTableRefused", Outcome.Refused,
                ["alter table unknown_t drop constraint if exists unknown_c;"]),

            // Round 5 Group C: date_trunc, extract, to_char, date::text, month/year intervals
            new("R5_5_DateTruncAllUnitsOnTimestampAndUtcTimestamptz", Outcome.Same,
                [
                    "create table t (id int primary key, ts timestamp, tz timestamptz);",
                    "insert into t values (1, '2026-05-17T14:35:49.123456', '2026-05-17T14:35:49.123456Z'), (2, '2026-01-01T00:05:00', '2026-01-01T00:05:00Z'), (3, null, null);",
                ],
                "select id, date_trunc('year', ts), date_trunc('quarter', ts), date_trunc('month', ts), date_trunc('week', ts), date_trunc('day', ts), date_trunc('hour', ts), date_trunc('minute', ts), date_trunc('day', tz at time zone 'UTC') from t order by id asc;"),

            new("R5_5_DateTruncOnDateRefused", Outcome.Refused,
                ["create table t (id int primary key, d date);"],
                "select date_trunc('month', d) from t;"),

            new("R5_5_DateTruncOnTimestamptzWithoutUtcRefused", Outcome.Refused,
                ["create table t (id int primary key, tz timestamptz);"],
                "select date_trunc('day', tz) from t;"),

            new("R5_5_ExtractAllFieldsWithIntCast", Outcome.Same,
                [
                    "create table t (id int primary key, d date, ts timestamp, tz timestamptz);",
                    "insert into t values (1, '2026-05-17', '2026-05-17T14:35:49', '2026-05-17T14:35:49Z'), (2, '2026-01-01', '2026-01-01T00:05:00', '2026-01-01T00:05:00Z'), (3, null, null, null);",
                ],
                "select id, extract(year from d)::int, extract(month from d)::int, extract(day from d)::int, extract(dow from d)::int, extract(isodow from d)::int, extract(doy from d)::int, extract(hour from ts)::int, extract(minute from ts)::int, extract(day from tz at time zone 'UTC')::int from t order by id asc;"),

            new("R5_5_ExtractWithoutIntCastRefused", Outcome.Refused,
                ["create table t (id int primary key, d date);"],
                "select extract(year from d) from t;"),

            new("R5_6_ToCharAndDateToText", Outcome.Same,
                [
                    "create table t (id int primary key, d date, ts timestamp);",
                    "insert into t values (1, '2026-05-17', '2026-05-17T14:35:49'), (2, null, null);",
                ],
                "select id, to_char(d, 'YYYY'), to_char(d, 'YYYY-MM'), to_char(ts, 'YYYY-MM-DD'), d::text from t order by id asc;"),

            // Round 5 Group D: row-value comparisons, SELECT * type propagation, recursive CTEs, DISTINCT ON
            new("R5_8_RowValueKeysetPaging", Outcome.Same,
                [
                    "create table t (id int primary key, total int not null);",
                    "insert into t values (1, 10), (2, 20), (3, 20), (4, 30);",
                ],
                "select id from t where (total, id) < (@p, @id) order by total desc, id desc;",
                Parameters: [("p", 20), ("id", 3)]),

            new("R5_8_RowValueWithTextWithoutCollateCRefused", Outcome.Refused,
                ["create table t (id int primary key, name text not null);"],
                "select id from t where (name, id) < ('b', 2);"),

            new("R5_9_SelectStarDerivedTableTopNPerGroup", Outcome.Same,
                [
                    "create table t (id int primary key, grp int not null, score int not null);",
                    "insert into t values (1, 1, 10), (2, 1, 30), (3, 2, 20), (4, 2, 20);",
                ],
                "select * from (select id, grp, score, row_number() over (partition by grp order by score desc, id asc) as rn from t) x where rn = 1 order by grp asc;"),

            new("R5_10_RecursiveCteWithDepthAndNullParent", Outcome.Same,
                [
                    "create table nodes (id int primary key, parent_id int);",
                    "insert into nodes values (1, null), (2, 1), (3, 2), (4, 1);",
                ],
                "with recursive tree(id, depth) as (select id, 0 from nodes where parent_id is null union all select n.id, t.depth + 1 from nodes n join tree t on n.parent_id = t.id) select id, depth from tree order by depth asc, id asc;"),

            new("R5_10_RecursiveCteTypeMismatchRefused", Outcome.Refused,
                ["create table nodes (id int primary key, parent_id int, name text not null);"],
                "with recursive tree(v) as (select id from nodes where parent_id is null union all select n.name from nodes n join tree t on n.parent_id = t.v) select v from tree;"),

            new("R5_11_DistinctOnWithNullsOrderAndLimit", Outcome.Same,
                [
                    "create table t (id int primary key, grp int, score int not null);",
                    "insert into t values (1, 1, 10), (2, 1, 30), (3, null, 5), (4, null, 25), (5, 2, 15);",
                ],
                "select distinct on (grp) grp, id, score from t order by grp asc nulls last, score desc, id asc limit 2;"),

            new("R5_11_DistinctOnWithoutMatchingOrderByRefused", Outcome.Refused,
                ["create table t (id int primary key, grp int);"],
                "select distinct on (grp) grp, id from t order by id asc;"),

            // Round 5 Group E: window frames, DELETE USING, position/strpos/concat_ws/multi-assign, @p::text is null or col = @p
            new("R5_12_WindowRowsBetweenFrame", Outcome.Same,
                ["create table t (id int primary key, v int not null);", "insert into t values (1, 10), (2, 20), (3, 30), (4, 40);"],
                "select id, sum(v) over (order by id rows between 1 preceding and current row) as rolling from t order by id asc;"),

            new("R5_12_WindowGroupsAndRangeOffsetRefused", Outcome.Refused,
                ["create table t (id int primary key, v int not null);"],
                "select id, sum(v) over (order by id groups between 1 preceding and current row) from t;"),

            new("R5_12_WindowRangeOffsetRefused", Outcome.Refused,
                ["create table t (id int primary key, v int not null);"],
                "select id, sum(v) over (order by v range between 10 preceding and current row) from t;"),

            new("R5_13_DeleteUsingWithTargetReturning", Outcome.Same,
                [
                    "create table items (id int primary key, name text not null);",
                    "create table doomed (item_id int primary key);",
                    "insert into items values (1, 'keep'), (2, 'drop'), (3, 'drop2');",
                    "insert into doomed values (2), (3);",
                ],
                "delete from items using doomed where items.id = doomed.item_id returning items.id;",
                VerifySql: "select id, name from items order by id asc;"),

            new("R5_14_PositionStrposConcatWsAndMultiAssignSet", Outcome.Same,
                [
                    "create table t (id int primary key, a int not null, b text not null);",
                    "insert into t values (1, 1, 'hello world');",
                    "update t set (a, b) = (42, 'foobar') where id = 1;",
                ],
                "select id, a, position('bar' in b), strpos(b, 'oo'), concat_ws('-', 'x', null, b, a), concat_ws(null, 'x', 'y') from t;"),

            new("R5_15_OptionalTextParamNullAndNonNull", Outcome.Same,
                [
                    "create table t (id int primary key, name text not null);",
                    "insert into t values (1, 'alice'), (2, 'bob');",
                ],
                "select id from t where (@q::text is null or name = @q) and (@m::text is null or name = @m) order by id asc;",
                Parameters: [("q", (string?)null), ("m", "bob")]),
        ];
    }
}
