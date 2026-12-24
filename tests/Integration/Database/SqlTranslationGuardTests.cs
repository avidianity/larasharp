using Xunit;

namespace Larasharp.Tests.Integration.Database;

/// <summary>Checks both duties of a runtime check: it fails where PostgreSQL fails, and it stays silent where PostgreSQL returns a value.</summary>
[Trait("Category", "Integration")]
public sealed class SqlTranslationGuardTests
{
    [Fact(SkipUnless = nameof(DatabaseTests.Configured), SkipType = typeof(DatabaseTests), Skip = "Set TEST_DATABASE_URL to a disposable PostgreSQL server.")]
    public Task GuardsFailOnlyWherePostgresFails() =>
        SqlGeneratedComparison.CompareAsync("GUARDS", SqlGuardQueries.Schema, SqlGuardQueries.Build, 10000);
}
