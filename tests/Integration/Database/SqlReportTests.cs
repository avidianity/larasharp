using Xunit;

namespace Larasharp.Tests.Integration.Database;

/// <summary>Runs the reports of <see cref="SqlReportCases"/> on both databases.</summary>
[Trait("Category", "Integration")]
public sealed class SqlReportTests
{
    [Fact(SkipUnless = nameof(DatabaseTests.Configured), SkipType = typeof(DatabaseTests), Skip = "Set TEST_DATABASE_URL to a disposable PostgreSQL server.")]
    public Task OrdinaryReportsTranslateAndMatch() =>
        SqlDatabasePair.RunCasesAsync(
            SqlReportCases.Schema,
            [.. SqlReportCases.Ratios, .. SqlReportCases.Changes, .. SqlReportCases.Lists, .. SqlReportCases.Constants]);
}
