using Xunit;

namespace Larasharp.Tests.Integration.Database;

/// <summary>Checks subqueries, common table expressions and views that SQLite computes in another way than PostgreSQL.</summary>
[Trait("Category", "Integration")]
public sealed class SqlTranslationShapeTests
{
    [Fact(SkipUnless = nameof(DatabaseTests.Configured), SkipType = typeof(DatabaseTests), Skip = "Set TEST_DATABASE_URL to a disposable PostgreSQL server.")]
    public Task AUnionWithAnOuterJoinReturnsTheSameRows() =>
        SqlDatabasePair.RunCasesAsync(SqlShapeCases.Schema, SqlShapeCases.Unions);

    [Fact(SkipUnless = nameof(DatabaseTests.Configured), SkipType = typeof(DatabaseTests), Skip = "Set TEST_DATABASE_URL to a disposable PostgreSQL server.")]
    public Task UnionsWithOuterJoinsReturnTheSameRows() =>
        SqlGeneratedComparison.CompareAsync("UNIONS", SqlLayeredQueries.Schema, SqlUnionQueries.Build, 1000);
}
