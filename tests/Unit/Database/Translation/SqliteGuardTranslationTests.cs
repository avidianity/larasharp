using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Targets;
using Xunit;

namespace Larasharp.Tests.Unit.Database.Translation;

/// <summary>Checks the SQL of runtime checks and the statements that are refused because a check cannot fail in the same cases as PostgreSQL.</summary>
public sealed class SqliteGuardTranslationTests
{
    private const string Schema = """
        create table e (id int primary key, n int, m int, a numeric(8, 2), b numeric(8, 2));
        create view high as select id from e where m <> 0 and n / m > 1;
        """;

    [Fact]
    public void ADivisionUsesEachDividendOnceInItsValue()
    {
        var single = Translate("select n / m as x from e;").Length;
        var nine = Translate($"select n{string.Concat(Enumerable.Repeat(" / m", 9))} as x from e;").Length;

        Assert.InRange(nine, single, 50_000);
    }

    [Fact]
    public void AnExpressionWhoseChecksBecomeTooLargeIsRefused()
    {
        var expression = "n / m";
        for (var i = 0; i < 12; i++)
            expression = $"(({expression}) / (({expression}) + 1))";

        Assert.Contains("characters of SQL", Refuse($"select {expression} as x from e;").Reason, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("select id, 1 / 0 as x from e;", "division by a constant zero")]
    [InlineData("select id, n / (2 - 2) as x from e;", "division by a constant zero")]
    [InlineData("select id, n / length('ab') as x from e;", "division by a constant expression")]
    [InlineData("select id, 70000::smallint as x from e;", "cast to 'SmallInt'")]
    [InlineData("select id, lead(n / m) over (order by id) as x from e;", "over an expression that can fail")]
    [InlineData("with e as (select 1 as id) select high.id from high, e;", "view 'high'")]
    public void AnErrorThatDependsOnThePlanIsRefused(string sql, string construct) =>
        Assert.Contains(construct, Refuse(sql).Construct, StringComparison.Ordinal);

    [Fact]
    public void AVirtualColumnThatCanFailIsRefusedAndAStoredOneIsNot()
    {
        const string Column = "create table v (n int, m int, q int generated always as (n / m) ";

        Assert.Contains("STORED", Assert.Single(Run(Column + "virtual);", SqlFileKind.Migration).Diagnostics).Suggestion, StringComparison.Ordinal);
        Assert.True(Run(Column + "stored);", SqlFileKind.Migration).Succeeded);
    }

    [Fact]
    public void AViewThatCanFailIsRefusedAfterItsTableIsRenamed()
    {
        var outputs = new SqliteTranslationTarget(Options).TranslateAll(
        [
            SqliteTranslationTargetTests.Parse("20260101000001_a.sql", SqlFileKind.Migration, Schema + "alter table e rename to f;"),
            SqliteTranslationTargetTests.Parse("q.sql", SqlFileKind.Query, "select id from high;"),
        ]);

        Assert.Contains("renamed", outputs[1].Diagnostics[0].Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void AQueryWithoutAnExpressionThatCanFailKeepsItsConditions()
    {
        var body = Translate("select id from e where m = 1 and n > 2;");

        Assert.Contains("\"m\" = 1", body, StringComparison.Ordinal);
        Assert.DoesNotContain("CASE", body, StringComparison.Ordinal);
    }

    private static SqliteTranslationOptions Options => new() { AllowApproximateNumeric = true };

    private static string Translate(string sql)
    {
        var output = Run(sql, SqlFileKind.Query);
        Assert.Empty(output.Diagnostics.Select(static d => d.Format()));
        return output.RenderedBody!;
    }

    private static SqlTranslationDiagnostic Refuse(string sql) => Run(sql, SqlFileKind.Query).Diagnostics[0];

    private static SqlTargetOutput Run(string sql, SqlFileKind kind) =>
        new SqliteTranslationTarget(Options).TranslateAll(
        [
            SqliteTranslationTargetTests.Parse("20260101000001_a.sql", SqlFileKind.Migration, Schema),
            SqliteTranslationTargetTests.Parse(kind == SqlFileKind.Query ? "q.sql" : "20260101000002_b.sql", kind, sql),
        ])[1];
}
