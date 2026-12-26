using System.Globalization;
using Xunit;

namespace Larasharp.Tests.Integration.Database;

/// <summary>Runs generated queries on both databases and reports each query with an unexpected outcome.</summary>
internal static class SqlGeneratedComparison
{
    private const int Partitions = 8;
    private const int ReportedFailures = 4000;
    private const int TranslatedTogether = 100;

    internal static async Task CompareAsync(string title, string schema, Func<IEnumerable<SqlGeneratedCase>> build, int expectedResults)
    {
        var queries = build().ToArray();
        var outcomes = await Task.WhenAll(Enumerable.Range(0, Partitions).Select(i => RunPartitionAsync(schema, queries.Where((_, n) => n % Partitions == i)))).ConfigureAwait(true);

        var all = outcomes.SelectMany(static o => o).ToArray();
        var tally = all.CountBy(static o => o.Outcome).ToDictionary(StringComparer.Ordinal);
        Console.WriteLine($"[SQL-TRANSLATION-{title}] " + string.Join(", ", tally.OrderBy(static t => t.Key, StringComparer.Ordinal)
            .Select(static t => string.Create(CultureInfo.InvariantCulture, $"{t.Key}={t.Value}"))));
        var failures = all.Select(static o => o.Failure).OfType<string>().Order(StringComparer.Ordinal).ToArray();
        Assert.True(failures.Length == 0, $"{failures.Length} generated queries differ:\n{string.Join('\n', failures.Take(ReportedFailures))}");
        Assert.True(tally["same"] >= expectedResults, $"Expected at least {expectedResults} equal results, got {tally["same"]}.");
    }

    /// <summary>Runs a part of the queries on its own pair of databases, so that the parts run at the same time.</summary>
    private static async Task<List<(string Outcome, string? Failure)>> RunPartitionAsync(string schema, IEnumerable<SqlGeneratedCase> queries)
    {
        var outcomes = new List<(string, string?)>();
        await SqlDatabasePair.RunAsync(schema, async (databases, ct) =>
        {
            foreach (var part in queries.Chunk(TranslatedTogether))
            {
                databases.TranslateAhead(part.Select(static test => test.Sql));
                foreach (var test in part)
                {
                    var (expected, actual) = await databases.RunAsync([test.Sql], null, ct).ConfigureAwait(false);
                    var outcome = Compare(expected, actual, test);
                    var isAccepted = outcome is "same" or "both fail" || outcome.Contains(", ", StringComparison.Ordinal);
                    outcomes.Add((outcome, isAccepted ? null : DescribeFailure(outcome, test, schema, expected, actual)));
                }
            }
        }).ConfigureAwait(false);
        return outcomes;
    }

    private static string DescribeFailure(string outcome, SqlGeneratedCase test, string schema, SqlRunResult expected, SqlRunResult actual)
    {
        var translated = outcome == "refused" ? string.Empty : $"\n  Translated: {SqlDatabasePair.Translate(schema, test.Sql)}";
        return $"{outcome} {test.Name}: {test.Sql}\n  PostgreSQL: {expected}\n  SQLite:     {actual}{translated}";
    }

    /// <summary>Names the outcome. A documented difference has its reason after a comma.</summary>
    private static string Compare(SqlRunResult postgres, SqlRunResult sqlite, SqlGeneratedCase test) => (postgres.Error, sqlite.Error) switch
    {
        (_, { } error) when error.StartsWith("refused", StringComparison.Ordinal) =>
            test.CanBeRefused && error.Contains("over an expression that can fail", StringComparison.Ordinal)
                ? "refused, window over a value that can fail"
                : "refused",
        (null, null) => SqlDatabasePair.FindDifference(postgres.Rows, sqlite.Rows) is null ? "same" : "different",
        (null, _) => AddReason("only SQLite fails", test.SqliteError),
        (_, null) => AddReason("only PostgreSQL fails", test.IsReordered ? "order of conditions" : test.PostgresError),
        _ => "both fail",
    };

    private static string AddReason(string outcome, string? reason) => reason is null ? outcome : $"{outcome}, {reason}";
}
