using Xunit;

namespace Larasharp.Tests.Integration.Database;

/// <summary>Checks the runtime checks of a value that another query level computes.</summary>
[Trait("Category", "Integration")]
public sealed class SqlTranslationLayerTests
{
    [Fact(SkipUnless = nameof(DatabaseTests.Configured), SkipType = typeof(DatabaseTests), Skip = "Set TEST_DATABASE_URL to a disposable PostgreSQL server.")]
    public Task LayeredReportsFailOnlyWherePostgresFails() =>
        SqlGeneratedComparison.CompareAsync("LAYERS", SqlLayeredQueries.Schema, SqlLayeredQueries.Build, 10000);
}
