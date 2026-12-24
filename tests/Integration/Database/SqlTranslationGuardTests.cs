using System.Globalization;
using Xunit;

namespace Larasharp.Tests.Integration.Database;

/// <summary>Checks both duties of a runtime check: it fails where PostgreSQL fails, and it stays silent where PostgreSQL returns a value.</summary>
[Trait("Category", "Integration")]
public sealed class SqlTranslationGuardTests
{
    private const int Partitions = 8;
    private const int ReportedFailures = 40;

    [Fact(SkipUnless = nameof(DatabaseTests.Configured), SkipType = typeof(DatabaseTests), Skip = "Set TEST_DATABASE_URL to a disposable PostgreSQL server.")]
    public async Task GuardsFailOnlyWherePostgresFails()
    {
        var outcomes = await Task.WhenAll(Enumerable.Range(0, Partitions).Select(RunPartitionAsync));

        var all = outcomes.SelectMany(static o => o).ToArray();
        var tally = all.CountBy(static o => o.Outcome).ToDictionary(StringComparer.Ordinal);
        Console.WriteLine("[SQL-TRANSLATION-GUARDS] " + string.Join(", ", tally.OrderBy(static t => t.Key, StringComparer.Ordinal)
            .Select(static t => string.Create(CultureInfo.InvariantCulture, $"{t.Key}={t.Value}"))));
        var failures = all.Select(static o => o.Failure).OfType<string>().Order(StringComparer.Ordinal).ToArray();
        Assert.True(failures.Length == 0, $"{failures.Length} guarded queries differ:\n{string.Join('\n', failures.Take(ReportedFailures))}");
        Assert.True(tally["same"] >= 10000, $"Expected at least 10000 equal results, got {tally["same"]}.");
    }

    /// <summary>Runs a part of the queries on its own pair of databases, so that the parts run at the same time.</summary>
    private static async Task<List<(string Outcome, string? Failure)>> RunPartitionAsync(int partition)
    {
        var outcomes = new List<(string, string?)>();
        await SqlDatabasePair.RunAsync(SqlGuardQueries.Schema, async (databases, ct) =>
        {
            foreach (var (name, sql, isReordered) in SqlGuardQueries.Build().Where((_, i) => i % Partitions == partition))
            {
                var (expected, actual) = await databases.RunAsync([sql], null, ct).ConfigureAwait(false);
                var outcome = Compare(expected, actual, isReordered);
                var isAccepted = outcome is "same" or "both fail" or "only PostgreSQL fails, order of conditions";
                outcomes.Add((outcome, isAccepted ? null : DescribeFailure(outcome, name, sql, expected, actual)));
            }
        }).ConfigureAwait(false);
        return outcomes;
    }

    private static string DescribeFailure(string outcome, string name, string sql, SqlRunResult expected, SqlRunResult actual)
    {
        var translated = outcome == "refused" ? string.Empty : $"\n  Translated: {SqlDatabasePair.Translate(SqlGuardQueries.Schema, sql)}";
        return $"{outcome} {name}: {sql}\n  PostgreSQL: {Describe(expected)}\n  SQLite:     {Describe(actual)}{translated}";
    }

    private static string Compare(SqlRunResult postgres, SqlRunResult sqlite, bool isReordered)
    {
        if (sqlite.Error?.StartsWith("refused", StringComparison.Ordinal) == true)
            return "refused";
        if (postgres.Error is null && sqlite.Error is null)
            return SqlDatabasePair.FindDifference(postgres.Rows, sqlite.Rows) is null ? "same" : "different";
        if (postgres.Error is not null && sqlite.Error is not null)
            return "both fail";
        if (postgres.Error is null)
            return "only SQLite fails";
        return isReordered ? "only PostgreSQL fails, order of conditions" : "only PostgreSQL fails";
    }

    private static string Describe(SqlRunResult result) => result.Error ?? string.Join("; ", result.Rows);
}
