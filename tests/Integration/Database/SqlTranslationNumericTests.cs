using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Database.Targets;
using Larasharp.Tests.Support.Database;
using System.Data.Common;
using System.Globalization;
using Xunit;

namespace Larasharp.Tests.Integration.Database;

/// <summary>Compares exact <c>numeric(p, s)</c> on both databases with random values. Every decimal must be equal, without a tolerance.</summary>
[Trait("Category", "Integration")]
public sealed class SqlTranslationNumericTests
{
    private const string Insert = "insert into n (id, a, b, c, z, q, big, price) values (@id, @a, @b, @c, @z, @q, @big, @price);";
    private const string ReadAll = "select id, a, b, c, z, q, big, price, total, half from n order by id;";

    private static readonly SqliteTranslationTarget Target = new(new SqliteTranslationOptions { AllowApproximateNumeric = true });
    private static readonly PostgresDatabaseDriver PostgresDriver = new();
    private static readonly SqliteDatabaseDriver SqliteDriver = new();

    [Fact(SkipUnless = nameof(DatabaseTests.Configured), SkipType = typeof(DatabaseTests), Skip = "Set TEST_DATABASE_URL to a disposable PostgreSQL server.")]
    public Task RandomDecimalsHaveTheSameResultsOnBothDatabases() =>
        RunAsync(static async (postgres, sqlite, ct) =>
        {
            await InsertRowsAsync(postgres, sqlite, ct).ConfigureAwait(false);
            var failures = new List<string>();
            foreach (var query in SqlNumericCases.RowExpressions.Select(static e => $"select id, {e} as v from n order by id")
                .Concat(SqlNumericCases.SmallRowExpressions.Select(static e => $"select id, {e} as v from n where abs(a) < 1000 and abs(b) < 100000 order by id"))
                .Concat(SqlNumericCases.Queries))
                await CompareAsync(postgres, sqlite, [query + ";"], null, failures, ct).ConfigureAwait(false);
            foreach (var write in SqlNumericCases.Writes)
                await CompareAsync(postgres, sqlite, [write + ";", ReadAll], null, failures, ct).ConfigureAwait(false);
            AssertNone(failures);
        });

    [Fact(SkipUnless = nameof(DatabaseTests.Configured), SkipType = typeof(DatabaseTests), Skip = "Set TEST_DATABASE_URL to a disposable PostgreSQL server.")]
    public Task RandomParametersHaveTheSameResultsOnBothDatabases() =>
        RunAsync(static async (postgres, sqlite, ct) =>
        {
            await InsertRowsAsync(postgres, sqlite, ct).ConfigureAwait(false);
            string[] queries =
            [
                "select count(*), min(id) from n where a = @p;", "select id from n where b > @p order by id;", "select id from n where a between @p and @p::numeric(9, 2) + 1 order by id;",
                "select id from n where a in (@p, 0) order by id;", "select id, a + @p, @p - a, coalesce(@p, a), coalesce(b, @p) from n where id < 5 order by id;",
                "select @p::numeric(12, 2) as v;", "select id, a * @p::numeric(9, 2) as v from n where id < 5 order by id;", "select sum(a) + @p from n;",
            ];
            var random = new SqlCaseRandom(7);
            var failures = new List<string>();
            for (var i = 0; i < 60; i++)
            {
                (string Name, object? Value)[] parameters = [("p", SqlNumericCases.NextDecimal(random, 2, 4))];
                foreach (var query in queries)
                    await CompareAsync(postgres, sqlite, [query], parameters, failures, ct).ConfigureAwait(false);
                await CompareAsync(postgres, sqlite, ["update n set a = coalesce(@p, a), b = b + @p where id < 9;", ReadAll], parameters, failures, ct).ConfigureAwait(false);
            }
            foreach (var parameter in new object?[] { null, 3, 7L, 100m, 0.10m, 1.500m, -0.05m })
            {
                foreach (var query in queries)
                    await CompareAsync(postgres, sqlite, [query], [("p", parameter)], failures, ct).ConfigureAwait(false);
            }
            AssertNone(failures);
        });

    [Fact(SkipUnless = nameof(DatabaseTests.Configured), SkipType = typeof(DatabaseTests), Skip = "Set TEST_DATABASE_URL to a disposable PostgreSQL server.")]
    public Task LiteralsAreRoundedAsInPostgres() =>
        RunAsync(static async (postgres, sqlite, ct) =>
        {
            var random = new SqlCaseRandom(11);
            var failures = new List<string>();
            for (var i = 0; i < 40; i++)
            {
                var columns = Enumerable.Range(0, 20).Select(_ =>
                {
                    var scale = random.Next(0, 8);
                    var value = SqlNumericCases.NextDecimal(random, scale, 5).ToString("F" + scale, CultureInfo.InvariantCulture);
                    var target = random.Next(0, 6);
                    return random.Next(3) switch
                    {
                        0 => $"({value})::numeric(12, {target})",
                        1 => $"round({value}::numeric(14, {scale}), {target})",
                        _ => $"round({value}::numeric(14, {scale}) / {random.Next(1, 400)}, {target})",
                    };
                });
                await CompareAsync(postgres, sqlite, [$"select {string.Join(", ", columns.Select(static (c, i) => $"{c} as c{i}"))};"], null, failures, ct).ConfigureAwait(false);
            }
            AssertNone(failures);
        });

    [Fact]
    public Task ValuesThatPostgresWouldRoundOrThatNeedMoreDigitsRaiseAnErrorOnSqlite() =>
        AssertEachCaseRaisesAsync(TestContext.Current.CancellationToken);

    private static async Task AssertEachCaseRaisesAsync(CancellationToken ct)
    {
        var source = SqliteDriver.CreateDataSource(DatabaseConnectionOptions.FromConnectionString("default", "sqlite", "Data Source=:memory:"));
        await using var sourceLifetime = source.ConfigureAwait(false);
        var sqlite = await source.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var sqliteLifetime = sqlite.ConfigureAwait(false);
        await SqlTranslationMatrixAndGeneratorTests.ExecuteRawAsync(sqlite, Translate(null), ct).ConfigureAwait(false);
        const string seed = "insert into n (id, a, b, c, z, q, big, price) values (1, 9999999999.99, 999999.9999, 0.999, 999999999999999, 2147483647, 9007199254740993, 1);";
        (string Sql, object? Parameter)[] cases =
        [
            ("update n set a = @p;", 0.005m), ("update n set a = @p;", 0.0050000000000000000001m), ("update n set a = @p;", 10000000000m),
            ("update n set a = @p;", 0.005), ("update n set a = a + 0.01;", null), ("select a * b * c from n;", null), ("select z + 1 from n;", null), ("select a * z from n;", null),
            ("select big + a from n;", null), ("select a * b * c - a * b * c from n;", null), ("select sum(a * 100000) from n;", null), ("select @p::numeric(5, 2);", 1.005m),
            ("select @p::numeric(5, 2);", 1000m), ("select a::numeric(5, 2) from n;", null), ("select b::smallint from n;", null), ("select id from n where a = @p;", 0.1234567890123456789m),
            ("select a + @p from n;", 0.001m), ("select a + @p from n;", 0.5), ("select coalesce(@p, a) from n;", 0.001m), ("select a = @p from n;", "abc"),
            ("select coalesce(c, a * a) from n union all select a * a from n;", null), ("select coalesce(z, 0.5) from n;", null),
        ];
        foreach (var (sql, parameter) in cases)
        {
            (string Name, object? Value)[] parameters = sql.Contains("@p", StringComparison.Ordinal) ? [("p", parameter)] : [];
            var transaction = await sqlite.BeginTransactionAsync(ct).ConfigureAwait(false);
            await using var transactionLifetime = transaction.ConfigureAwait(false);
            var seeded = await SqlTranslationMatrixAndGeneratorTests.QueryRowsAsync(sqlite, SqliteDriver, Translate(seed), null, ct, transaction).ConfigureAwait(false);
            Assert.Null(seeded.Error);
            var result = await SqlTranslationMatrixAndGeneratorTests.QueryRowsAsync(sqlite, SqliteDriver, Translate(sql), parameters, ct, transaction).ConfigureAwait(false);
            Assert.True(result.Error is not null, $"{sql} with {parameter} gave {string.Join("; ", result.Rows)}");
            await transaction.RollbackAsync(ct).ConfigureAwait(false);
        }
    }

    [Fact]
    public void ConstructsWithoutAnExactTranslationAreRefused()
    {
        foreach (var sql in SqlNumericCases.Refused)
        {
            var output = Target.TranslateAll(ParseWithSchema(sql + ";"))[^1];
            Assert.False(output.Succeeded, $"{sql} was translated to {output.RenderedBody}");
        }
    }

    private static Task RunAsync(Func<DbConnection, DbConnection, CancellationToken, Task> run) =>
        TemplateDatabase.RunFreshAsync(
            Environment.GetEnvironmentVariable("TEST_DATABASE_URL")!,
            async connectionString =>
            {
                var ct = TestContext.Current.CancellationToken;
                var postgresSource = PostgresDriver.CreateDataSource(DatabaseConnectionOptions.FromConnectionString("default", "pgsql", connectionString));
                await using var postgresSourceLifetime = postgresSource.ConfigureAwait(false);
                var sqliteSource = SqliteDriver.CreateDataSource(DatabaseConnectionOptions.FromConnectionString("default", "sqlite", "Data Source=:memory:"));
                await using var sqliteSourceLifetime = sqliteSource.ConfigureAwait(false);
                var postgres = await postgresSource.OpenConnectionAsync(ct).ConfigureAwait(false);
                await using var postgresLifetime = postgres.ConfigureAwait(false);
                var sqlite = await sqliteSource.OpenConnectionAsync(ct).ConfigureAwait(false);
                await using var sqliteLifetime = sqlite.ConfigureAwait(false);
                await SqlTranslationMatrixAndGeneratorTests.ExecuteRawAsync(postgres, SqlNumericCases.Schema, ct).ConfigureAwait(false);
                await SqlTranslationMatrixAndGeneratorTests.ExecuteRawAsync(sqlite, Translate(null), ct).ConfigureAwait(false);
                await run(postgres, sqlite, ct).ConfigureAwait(false);
            },
            TestContext.Current.CancellationToken);

    private static async Task InsertRowsAsync(DbConnection postgres, DbConnection sqlite, CancellationToken ct)
    {
        var random = new SqlCaseRandom(20261224);
        var translated = Translate(Insert);
        // A generated column can overflow, and then both databases must reject the row.
        for (var id = 1; id <= SqlNumericCases.RowCount; id++)
        {
            var row = SqlNumericCases.CreateRow(id, random);
            var expected = await SqlTranslationMatrixAndGeneratorTests.QueryRowsAsync(postgres, PostgresDriver, Insert, row, ct).ConfigureAwait(false);
            var actual = await SqlTranslationMatrixAndGeneratorTests.QueryRowsAsync(sqlite, SqliteDriver, translated, row, ct).ConfigureAwait(false);
            Assert.True((expected.Error is null) == (actual.Error is null), $"{SqlNumericCases.Describe(row)}: {expected.Error} {actual.Error}");
        }
    }

    private static async Task CompareAsync(
        DbConnection postgres,
        DbConnection sqlite,
        string[] scripts,
        (string Name, object? Value)[]? parameters,
        List<string> failures,
        CancellationToken ct)
    {
        var expected = await RunScriptsAsync(postgres, PostgresDriver, scripts, parameters, ct).ConfigureAwait(false);
        string[] translated;
        try
        {
            translated = [.. scripts.Select(Translate)];
        }
        catch (InvalidOperationException ex)
        {
            failures.Add($"{scripts[0]} refused: {ex.Message}");
            return;
        }
        var actual = await RunScriptsAsync(sqlite, SqliteDriver, translated, parameters, ct).ConfigureAwait(false);
        if (expected.Error is not null || actual.Error is not null || FindDifference(expected.Rows, actual.Rows) is not null)
        {
            var difference = expected.Error ?? actual.Error ?? FindDifference(expected.Rows, actual.Rows);
            failures.Add($"{scripts[0]} [{(parameters is null ? "" : SqlNumericCases.Describe(parameters))}]\n  {difference}\n  {translated[0]}");
        }
    }

    private static async Task<(string[] Columns, string[] Rows, string? Error)> RunScriptsAsync(
        DbConnection connection,
        IDatabaseDriver driver,
        string[] scripts,
        (string Name, object? Value)[]? parameters,
        CancellationToken ct)
    {
        var transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using var transactionLifetime = transaction.ConfigureAwait(false);
        (string[] Columns, string[] Rows, string? Error) result = ([], [], null);
        foreach (var script in scripts)
        {
            var used = script.Contains("@p", StringComparison.Ordinal) ? parameters : null;
            result = await SqlTranslationMatrixAndGeneratorTests.QueryRowsAsync(connection, driver, script, used, ct, transaction).ConfigureAwait(false);
            if (result.Error is not null)
                break;
        }
        await transaction.RollbackAsync(ct).ConfigureAwait(false);
        return result;
    }

    private static string? FindDifference(string[] expected, string[] actual)
    {
        if (expected.Length != actual.Length)
            return $"{expected.Length} rows, but {actual.Length} on SQLite";
        for (var i = 0; i < expected.Length; i++)
        {
            var expectedCells = expected[i].Split('|');
            var actualCells = actual[i].Split('|');
            if (expectedCells.Length != actualCells.Length || !expectedCells.Zip(actualCells).All(static p => SameNumber(p.First, p.Second)))
                return $"PostgreSQL {expected[i]}, SQLite {actual[i]}";
        }
        return null;
    }

    private static bool SameNumber(string expected, string actual)
    {
        if (string.Equals(expected, actual, StringComparison.Ordinal))
            return true;
        return expected.Contains(':', StringComparison.Ordinal)
            && actual.Contains(':', StringComparison.Ordinal)
            && decimal.TryParse(expected.Split(':')[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var x)
            && decimal.TryParse(actual.Split(':')[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var y)
            && x == y;
    }

    private static string Translate(string? query)
    {
        var output = Target.TranslateAll(ParseWithSchema(query))[^1];
        return output.Succeeded
            ? output.RenderedBody!
            : throw new InvalidOperationException(string.Join('\n', output.Diagnostics.Select(static d => d.Format())));
    }

    private static List<ParsedSqlFile> ParseWithSchema(string? query)
    {
        List<ParsedSqlFile> files = [SqlTranslationGeneratedQueryTests.Parse("20260101000001_n.sql", SqlFileKind.Migration, SqlNumericCases.Schema)];
        if (query is not null)
            files.Add(SqlTranslationGeneratedQueryTests.Parse("case.sql", SqlFileKind.Query, query));
        return files;
    }

    private static void AssertNone(List<string> failures) =>
        Assert.True(failures.Count == 0, $"{failures.Count} statements differ:\n{string.Join('\n', failures.Take(40))}");
}
