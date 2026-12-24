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
        SqlDatabasePair.RunCasesAsync(SqlGuardCases.Schema, Groups[group]);
}
