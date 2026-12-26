using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Database.Targets;
using Larasharp.Tests.Support.Database;
using System.Data.Common;
using System.Globalization;
using Xunit;

namespace Larasharp.Tests.Integration.Database;

/// <summary>A PostgreSQL and an SQLite database with the same schema, which run the same statements to compare the results.</summary>
internal sealed class SqlDatabasePair
{
    private static readonly SqliteTranslationTarget Target = new(new SqliteTranslationOptions { AllowApproximateNumeric = true });
    private static readonly PostgresDatabaseDriver PostgresDriver = new();
    private static readonly SqliteDatabaseDriver SqliteDriver = new();

    private readonly string schema;
    private readonly DbConnection postgres;
    private readonly DbConnection sqlite;
    private readonly Dictionary<string, SqlTargetOutput> translations = new(StringComparer.Ordinal);

    private SqlDatabasePair(string schema, DbConnection postgres, DbConnection sqlite) =>
        (this.schema, this.postgres, this.sqlite) = (schema, postgres, sqlite);

    /// <summary>Creates both databases and removes them after the run.</summary>
    internal static Task RunAsync(string schema, Func<SqlDatabasePair, CancellationToken, Task> run) =>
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
                await SqlTranslationMatrixAndGeneratorTests.ExecuteRawAsync(postgres, schema, ct).ConfigureAwait(false);
                await SqlTranslationMatrixAndGeneratorTests.ExecuteRawAsync(sqlite, Translate(schema, null), ct).ConfigureAwait(false);
                await run(new SqlDatabasePair(schema, postgres, sqlite), ct).ConfigureAwait(false);
            },
            TestContext.Current.CancellationToken);

    /// <summary>Runs each statement on both databases and compares the outcome with the expected one.</summary>
    internal static Task RunCasesAsync(string schema, IReadOnlyList<SqlResultCase> cases) =>
        RunAsync(schema, async (databases, ct) =>
        {
            var failures = new List<string>();
            foreach (var test in cases)
            {
                var (expected, actual) = await databases.RunAsync([test.Sql], test.Parameters, ct).ConfigureAwait(false);
                var outcome = Classify(expected, actual);
                if (outcome != test.Expected.ToString())
                    failures.Add($"{outcome}, but expected {test.Expected}: {test.Sql}\n  PostgreSQL: {expected}\n  SQLite:     {actual}");
            }
            Assert.True(failures.Count == 0, $"{failures.Count} statements differ:\n{string.Join('\n', failures)}");
        });

    private static string Classify(SqlRunResult postgres, SqlRunResult sqlite) => (postgres.Error, sqlite.Error) switch
    {
        (_, { } error) when error.StartsWith("refused", StringComparison.Ordinal) => nameof(SqlResultOutcome.Refused),
        (null, null) => FindDifference(postgres.Rows, sqlite.Rows) ?? nameof(SqlResultOutcome.Same),
        (null, _) => nameof(SqlResultOutcome.SqliteRaises),
        (_, null) => "only PostgreSQL fails",
        _ => nameof(SqlResultOutcome.BothFail),
    };

    /// <summary>Translates queries together, as the command does, because a translation of the schema for each query takes most of the time.</summary>
    internal void TranslateAhead(IEnumerable<string> queries)
    {
        var added = queries.Where(query => !translations.ContainsKey(query)).Distinct(StringComparer.Ordinal).ToArray();
        foreach (var (query, output) in added.Zip(TranslateFiles(schema, added).Skip(1)))
            translations.Add(query, output);
    }

    /// <summary>Runs one statement on both databases and keeps its changes.</summary>
    internal async Task<(SqlRunResult Postgres, SqlRunResult Sqlite)> InsertAsync(string sql, (string Name, object? Value)[] row, CancellationToken ct)
    {
        var expected = await SqlTranslationMatrixAndGeneratorTests.QueryRowsAsync(postgres, PostgresDriver, sql, row, ct).ConfigureAwait(false);
        var actual = await SqlTranslationMatrixAndGeneratorTests.QueryRowsAsync(sqlite, SqliteDriver, TranslateOnce(sql), row, ct).ConfigureAwait(false);
        return (new SqlRunResult(expected.Rows, expected.Error), new SqlRunResult(actual.Rows, actual.Error));
    }

    /// <summary>Runs the statements in one transaction, rolls it back, and returns the rows of the last one. A refused translation counts as an error.</summary>
    internal async Task<(SqlRunResult Postgres, SqlRunResult Sqlite)> RunAsync(string[] scripts, (string Name, object? Value)[]? parameters, CancellationToken ct)
    {
        var expected = await RunScriptsAsync(postgres, PostgresDriver, scripts, parameters, ct).ConfigureAwait(false);
        string[] translated;
        try
        {
            translated = [.. scripts.Select(TranslateOnce)];
        }
        catch (InvalidOperationException ex)
        {
            return (expected, new SqlRunResult([], "refused: " + ex.Message));
        }
        return (expected, await RunScriptsAsync(sqlite, SqliteDriver, translated, parameters, ct).ConfigureAwait(false));
    }

    internal static string? FindDifference(string[] expected, string[] actual)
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

    internal static string Translate(string schema, string? query) => Render(TranslateFile(schema, query));

    /// <summary>Translates the schema and the query, and returns the output of the query, or of the schema when there is no query.</summary>
    internal static SqlTargetOutput TranslateFile(string schema, string? query) => TranslateFiles(schema, query is null ? [] : [query])[^1];

    private static IReadOnlyList<SqlTargetOutput> TranslateFiles(string schema, string[] queries) => Target.TranslateAll(
    [
        SqlTranslationGeneratedQueryTests.Parse("20260101000001_n.sql", SqlFileKind.Migration, schema),
        .. queries.Select(static query => SqlTranslationGeneratedQueryTests.Parse("case.sql", SqlFileKind.Query, query)),
    ]);

    private static string Render(SqlTargetOutput output) => output.Succeeded
        ? output.RenderedBody!
        : throw new InvalidOperationException(string.Join('\n', output.Diagnostics.Select(static d => d.Format())));

    /// <summary>Translates a script the first time only, because its translation does not depend on the parameters or the rows.</summary>
    private string TranslateOnce(string script)
    {
        if (!translations.TryGetValue(script, out var output))
            translations.Add(script, output = TranslateFile(schema, script));
        return Render(output);
    }

    private static async Task<SqlRunResult> RunScriptsAsync(
        DbConnection connection,
        IDatabaseDriver driver,
        string[] scripts,
        (string Name, object? Value)[]? parameters,
        CancellationToken ct)
    {
        var transaction = await connection.BeginTransactionAsync(ct).ConfigureAwait(false);
        await using var transactionLifetime = transaction.ConfigureAwait(false);
        var result = new SqlRunResult([], null);
        foreach (var script in scripts)
        {
            var used = script.Contains("@p", StringComparison.Ordinal) ? parameters : null;
            var (_, rows, error) = await SqlTranslationMatrixAndGeneratorTests.QueryRowsAsync(connection, driver, script, used, ct, transaction).ConfigureAwait(false);
            result = new SqlRunResult(rows, error);
            if (error is not null)
                break;
        }
        await transaction.RollbackAsync(ct).ConfigureAwait(false);
        return result;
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
}
