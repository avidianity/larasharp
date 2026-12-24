using Xunit;

namespace Larasharp.Tests.Integration.Database;

/// <summary>Runs the statements of <see cref="SqlGuardCases"/> on both databases.</summary>
[Trait("Category", "Integration")]
public sealed class SqlGuardCaseTests
{
    private static readonly Dictionary<string, SqlResultCase[]> Groups = new(StringComparer.Ordinal)
    {
        [nameof(SqlGuardCases.Values)] = SqlGuardCases.Values,
        [nameof(SqlGuardCases.Filters)] = SqlGuardCases.Filters,
        [nameof(SqlGuardCases.Windows)] = SqlGuardCases.Windows,
        [nameof(SqlGuardCases.Constants)] = SqlGuardCases.Constants,
        [nameof(SqlGuardCases.Parameters)] = SqlGuardCases.Parameters,
        [nameof(SqlGuardCases.Chains)] = SqlGuardCases.Chains,
        [nameof(SqlGuardCases.Combined)] = SqlGuardCases.Combined,
    };

    [Theory(SkipUnless = nameof(DatabaseTests.Configured), SkipType = typeof(DatabaseTests), Skip = "Set TEST_DATABASE_URL to a disposable PostgreSQL server.")]
    [InlineData(nameof(SqlGuardCases.Values))]
    [InlineData(nameof(SqlGuardCases.Filters))]
    [InlineData(nameof(SqlGuardCases.Windows))]
    [InlineData(nameof(SqlGuardCases.Constants))]
    [InlineData(nameof(SqlGuardCases.Parameters))]
    [InlineData(nameof(SqlGuardCases.Chains))]
    [InlineData(nameof(SqlGuardCases.Combined))]
    public Task AStatementFailsOnlyWherePostgresFails(string group) =>
        SqlDatabasePair.RunAsync(SqlGuardCases.Schema, async (databases, ct) =>
        {
            var failures = new List<string>();
            foreach (var test in Groups[group])
            {
                var (expected, actual) = await databases.RunAsync([test.Sql], test.Parameters, ct).ConfigureAwait(false);
                var outcome = Classify(expected, actual);
                if (outcome != test.Expected.ToString())
                    failures.Add($"{outcome}, but expected {test.Expected}: {test.Sql}\n  PostgreSQL: {expected.Error ?? string.Join("; ", expected.Rows)}\n  SQLite:     {actual.Error ?? string.Join("; ", actual.Rows)}");
            }
            Assert.True(failures.Count == 0, $"{failures.Count} statements differ:\n{string.Join('\n', failures)}");
        });

    private static string Classify(SqlRunResult postgres, SqlRunResult sqlite) => (postgres.Error, sqlite.Error) switch
    {
        (_, { } error) when error.StartsWith("refused", StringComparison.Ordinal) => nameof(SqlResultOutcome.Refused),
        (null, null) => SqlDatabasePair.FindDifference(postgres.Rows, sqlite.Rows) ?? nameof(SqlResultOutcome.Same),
        (null, _) => nameof(SqlResultOutcome.SqliteRaises),
        (_, null) => "only PostgreSQL fails",
        _ => nameof(SqlResultOutcome.BothFail),
    };
}
