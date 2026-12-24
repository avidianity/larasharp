using System.Globalization;
using Xunit;

namespace Larasharp.Tests.Integration.Database;

/// <summary>Checks both duties of a runtime check: it fails where PostgreSQL fails, and it stays silent where PostgreSQL returns a value.</summary>
[Trait("Category", "Integration")]
public sealed class SqlTranslationGuardTests
{
    private const int Partitions = 8;
    private const int ReportedFailures = 40;
    private const string OrderOfConditions = "only PostgreSQL fails, order of conditions";
    private const string RefusedWindow = "refused, window over a value that can fail";

    [Fact(SkipUnless = nameof(DatabaseTests.Configured), SkipType = typeof(DatabaseTests), Skip = "Set TEST_DATABASE_URL to a disposable PostgreSQL server.")]
    public Task GuardsFailOnlyWherePostgresFails() =>
        CompareAsync("GUARDS", SqlGuardQueries.Schema, SqlGuardQueries.Build);

    [Fact(SkipUnless = nameof(DatabaseTests.Configured), SkipType = typeof(DatabaseTests), Skip = "Set TEST_DATABASE_URL to a disposable PostgreSQL server.")]
    public Task LayeredReportsFailOnlyWherePostgresFails() =>
        CompareAsync("LAYERS", SqlLayeredQueries.Schema, SqlLayeredQueries.Build);

    private static async Task CompareAsync(string title, string schema, Func<IEnumerable<SqlGeneratedCase>> build)
    {
        var outcomes = await Task.WhenAll(Enumerable.Range(0, Partitions).Select(i => RunPartitionAsync(schema, build().Where((_, n) => n % Partitions == i)))).ConfigureAwait(true);

        var all = outcomes.SelectMany(static o => o).ToArray();
        var tally = all.CountBy(static o => o.Outcome).ToDictionary(StringComparer.Ordinal);
        Console.WriteLine($"[SQL-TRANSLATION-{title}] " + string.Join(", ", tally.OrderBy(static t => t.Key, StringComparer.Ordinal)
            .Select(static t => string.Create(CultureInfo.InvariantCulture, $"{t.Key}={t.Value}"))));
        var failures = all.Select(static o => o.Failure).OfType<string>().Order(StringComparer.Ordinal).ToArray();
        Assert.True(failures.Length == 0, $"{failures.Length} generated queries differ:\n{string.Join('\n', failures.Take(ReportedFailures))}");
        Assert.True(tally["same"] >= 10000, $"Expected at least 10000 equal results, got {tally["same"]}.");
    }

    /// <summary>Runs a part of the queries on its own pair of databases, so that the parts run at the same time.</summary>
    private static async Task<List<(string Outcome, string? Failure)>> RunPartitionAsync(string schema, IEnumerable<SqlGeneratedCase> queries)
    {
        var outcomes = new List<(string, string?)>();
        await SqlDatabasePair.RunAsync(schema, async (databases, ct) =>
        {
            foreach (var test in queries)
            {
                var (expected, actual) = await databases.RunAsync([test.Sql], null, ct).ConfigureAwait(false);
                var outcome = Compare(expected, actual, test);
                var isAccepted = outcome is "same" or "both fail" or OrderOfConditions or RefusedWindow;
                outcomes.Add((outcome, isAccepted ? null : DescribeFailure(outcome, test, schema, expected, actual)));
            }
        }).ConfigureAwait(false);
        return outcomes;
    }

    private static string DescribeFailure(string outcome, SqlGeneratedCase test, string schema, SqlRunResult expected, SqlRunResult actual)
    {
        var translated = outcome == "refused" ? string.Empty : $"\n  Translated: {SqlDatabasePair.Translate(schema, test.Sql)}";
        return $"{outcome} {test.Name}: {test.Sql}\n  PostgreSQL: {expected}\n  SQLite:     {actual}{translated}";
    }

    private static string Compare(SqlRunResult postgres, SqlRunResult sqlite, SqlGeneratedCase test) => (postgres.Error, sqlite.Error) switch
    {
        (_, { } error) when error.StartsWith("refused", StringComparison.Ordinal) =>
            test.CanBeRefused && error.Contains("over an expression that can fail", StringComparison.Ordinal) ? RefusedWindow : "refused",
        (null, null) => SqlDatabasePair.FindDifference(postgres.Rows, sqlite.Rows) is null ? "same" : "different",
        (null, _) => "only SQLite fails",
        (_, null) => test.IsReordered ? OrderOfConditions : "only PostgreSQL fails",
        _ => "both fail",
    };
}
