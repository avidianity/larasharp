using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Database.Parsing;
using Larasharp.Framework.Database.Targets;
using Larasharp.Tests.Support.Database;
using System.Collections.Frozen;
using System.Data.Common;
using System.Globalization;
using Xunit;

namespace Larasharp.Tests.Integration.Database;

/// <summary>Runs every statement of <see cref="SqlGeneratedQueries"/> on both databases and compares columns, rows and value types.</summary>
[Trait("Category", "Integration")]
public sealed class SqlTranslationGeneratedQueryTests
{
    /// <summary>Constructs that PostgreSQL accepts and the translator refuses, because SQLite cannot give the same value.</summary>
    private static readonly FrozenSet<string> AcceptedRefusals = new[]
    {
        // PostgreSQL computes these with exact decimals.
        "arithmetic '*' on numeric (sum(bigint) and avg() are numeric)",
        "arithmetic '+' on numeric (sum(bigint) and avg() are numeric)",
        "arithmetic '-' on numeric (sum(bigint) and avg() are numeric)",
        "arithmetic '/' on numeric (sum(bigint) and avg() are numeric)",
        "modulo (%)",
        // Rounding would evaluate a computed double more than once.
        "SELECT output conversion",
        "cast to 'BigInt'",
        "cast to 'Integer'",
        // PostgreSQL and SQLite format doubles and averages differently.
        "cast to 'Text'",
        // Text order depends on the collation.
        "ORDER BY",
    }.ToFrozenSet(StringComparer.Ordinal);

    [Fact(SkipUnless = nameof(DatabaseTests.Configured), SkipType = typeof(DatabaseTests), Skip = "Set TEST_DATABASE_URL to a disposable PostgreSQL server.")]
    public Task GeneratedQueriesHaveTheSameResultsOnBothDatabasesOrAreRefused() =>
        TemplateDatabase.RunFreshAsync(
            Environment.GetEnvironmentVariable("TEST_DATABASE_URL")!,
            static async postgresConnectionString =>
            {
                var ct = TestContext.Current.CancellationToken;
                var postgresDriver = new PostgresDatabaseDriver();
                var sqliteDriver = new SqliteDatabaseDriver();
                var postgresSource = postgresDriver.CreateDataSource(PostgresConnectionOptions.FromConnectionString("default", postgresConnectionString));
                await using var postgresSourceLifetime = postgresSource.ConfigureAwait(false);
                var sqliteSource = sqliteDriver.CreateDataSource(SqliteConnectionOptions.FromConnectionString("default", "Data Source=:memory:"));
                await using var sqliteSourceLifetime = sqliteSource.ConfigureAwait(false);
                var postgres = await postgresSource.OpenConnectionAsync(ct).ConfigureAwait(false);
                await using var postgresLifetime = postgres.ConfigureAwait(false);
                var sqlite = await sqliteSource.OpenConnectionAsync(ct).ConfigureAwait(false);
                await using var sqliteLifetime = sqlite.ConfigureAwait(false);

                await CompareAllAsync(postgres, postgresDriver, sqlite, sqliteDriver, ct).ConfigureAwait(false);
            },
            TestContext.Current.CancellationToken);

    private static async Task CompareAllAsync(
        DbConnection postgres,
        PostgresDatabaseDriver postgresDriver,
        DbConnection sqlite,
        SqliteDatabaseDriver sqliteDriver,
        CancellationToken ct)
    {
        var target = new SqliteTranslationTarget();
        var schema = Parse("20260101000001_sales.sql", SqlFileKind.Migration, SqlGeneratedQueries.Schema);
        await SqlTranslationMatrixAndGeneratorTests.ExecuteRawAsync(postgres, SqlGeneratedQueries.Schema, ct).ConfigureAwait(false);
        await SqlTranslationMatrixAndGeneratorTests.ExecuteRawAsync(sqlite, target.Translate(schema).RenderedBody!, ct).ConfigureAwait(false);

        var tally = new Dictionary<string, int>(StringComparer.Ordinal);
        var failures = new List<string>();
        // A translation of the schema for each query takes most of the time.
        foreach (var ((name, sql), output) in SqlGeneratedQueries.Build().Chunk(100).SelectMany(part =>
            part.Zip(target.TranslateAll([schema, .. part.Select(static query => Parse("generated.sql", SqlFileKind.Query, query.Sql))]).Skip(1))))
        {
            var expected = await SqlTranslationMatrixAndGeneratorTests.ExecuteInRollbackAsync(postgres, postgresDriver, sql, null, ct).ConfigureAwait(false);
            string outcome;
            if (!output.Succeeded)
            {
                var construct = output.Diagnostics[0].Construct;
                if (expected.Error is null && !AcceptedRefusals.Contains(construct))
                    failures.Add($"{name} is refused without a documented reason: {sql}\n  {output.Diagnostics[0].Format()}");
                outcome = expected.Error is null ? $"refused, accepted by PostgreSQL: {construct}" : "refused, rejected by PostgreSQL";
            }
            else
            {
                var actual = await SqlTranslationMatrixAndGeneratorTests.ExecuteInRollbackAsync(sqlite, sqliteDriver, output.RenderedBody!, null, ct).ConfigureAwait(false);
                outcome = Compare(expected, actual);
                if (outcome is not ("same" or "both fail" or "guarded"))
                    failures.Add($"{name}: {sql}\n  SQLite SQL: {output.RenderedBody}\n  PostgreSQL: {SqlResultComparison.Describe(expected)}\n  SQLite:     {SqlResultComparison.Describe(actual)}");
            }
            tally[outcome] = tally.GetValueOrDefault(outcome) + 1;
        }

        Console.WriteLine("[SQL-TRANSLATION-GENERATED-QUERIES] " + string.Join(", ", tally.OrderBy(static t => t.Key, StringComparer.Ordinal)
            .Select(static t => string.Create(CultureInfo.InvariantCulture, $"{t.Key}={t.Value}"))));
        Assert.True(failures.Count == 0, $"{failures.Count} generated queries differ:\n{string.Join('\n', failures.Take(20))}");
        Assert.True(tally["same"] >= 5000, $"Expected at least 5000 equal results, got {tally["same"]}.");
    }

    private static string Compare(
        (string[] Columns, string[] Rows, string? Error) postgres,
        (string[] Columns, string[] Rows, string? Error) sqlite)
    {
        if (postgres.Error is null && sqlite.Error?.Contains("average is too large to round exactly", StringComparison.Ordinal) == true)
            return "guarded";
        if (postgres.Error is not null || sqlite.Error is not null)
            return postgres.Error is not null && sqlite.Error is not null ? "both fail" : "one fails";
        return SqlResultComparison.SameResult(postgres, sqlite) ? "same" : "different";
    }

    internal static ParsedSqlFile Parse(string fileName, SqlFileKind kind, string sql)
    {
        var (parsed, errors) = PostgresSourceParser.ParseFile($"database/pgsql/{fileName}", fileName, kind, "pgsql", sql);
        Assert.Empty(errors);
        return parsed!;
    }
}
