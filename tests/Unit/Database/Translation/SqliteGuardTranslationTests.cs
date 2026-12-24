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
    [InlineData("select id, lead(q) over (order by id) as x from (select id, n / m as q from e) s;", "over an expression that can fail")]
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

    [Theory]
    [InlineData("select n / m as x from e where m > 0;")]
    [InlineData("select n / m as x from e where 0 < m and n > 1;")]
    [InlineData("select n / m as x from e where m in (1, 2);")]
    [InlineData("select n / m as x from e where m not in (0, 9);")]
    [InlineData("select n / m as x from e where m between 1 and 5;")]
    [InlineData("select n / m as x from e where not (m = 0);")]
    [InlineData("select case when m <> 0 then n / m end as x from e;")]
    [InlineData("select case when m = 0 then 0 else n / m end as x from e;")]
    public void ADivisorThatAConditionProvesNotZeroNeedsNoCheck(string sql) =>
        Assert.DoesNotContain("division by zero", Translate(sql), StringComparison.Ordinal);

    [Theory]
    [InlineData("select n / m as x from e where m >= 0;")]
    [InlineData("select n / m as x from e where m in (0, 1);")]
    [InlineData("select n / m as x from e where m not in (1, 2);")]
    [InlineData("select n / m as x from e where m between -1 and 5;")]
    [InlineData("select n / m as x from e where m not between 1 and 5;")]
    [InlineData("select n / m as x from e where m > 0 or n > 0;")]
    [InlineData("select n / m as x from e where n > 0;")]
    [InlineData("select case when m > 0 then 1 else n / m end as x from e;")]
    public void ADivisorThatCanBeZeroKeepsItsCheck(string sql) =>
        Assert.Contains("division by zero", Translate(sql), StringComparison.Ordinal);

    [Fact]
    public void AConditionReachesOnlyTheBranchOfAUnionThatItFilters()
    {
        const string Rows = "(select id, n / m as x from e where m > 0 and n::smallint > 0)";
        var body = Translate($"select id, x from {Rows} r union all select id, x from {Rows} r where id < 77;");

        Assert.DoesNotContain("77", body[..body.IndexOf("UNION ALL", StringComparison.Ordinal)], StringComparison.Ordinal);
    }

    [Fact]
    public void AConditionDoesNotReachACteThatTheStatementReadsTwice()
    {
        var body = Translate("""
            with s as (select id, n, m from e limit 9), r as (select id, n / m as x from s where m > 0 and (n / m)::smallint > 1)
            select s.id, r.x from s left join r on r.id = s.id and r.x > 77;
            """);

        Assert.DoesNotContain("77", body[..body.IndexOf("\"r\" AS", StringComparison.Ordinal)], StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("@take", 200)]
    [InlineData("@take::int", 800)]
    public void APageSizeHasAShortCheck(string size, int length) =>
        Assert.InRange(Translate($"select id from e order by id limit {size};").Length, 60, 60 + length);

    [Theory]
    [InlineData("limit @size offset (@page - 1) * @size")]
    [InlineData("offset ((@page - 1) * @size)::int")]
    [InlineData("offset (@page::int - 1) * @size::int")]
    public void APageCanBeComputedFromParameters(string clause) =>
        Assert.Contains("OFFSET is not a row count", Translate($"select id from e order by id {clause};"), StringComparison.Ordinal);

    [Fact]
    public void ARefusedPageExpressionShowsTheFormThatWorks() =>
        Assert.Contains("offset (@page::int - 1) * @size::int", Refuse("select id from e order by id offset 1.5 * @page::numeric;").Suggestion, StringComparison.Ordinal);

    [Theory]
    [InlineData("select sum(n * n * (1 + n / 100.0)) as x from e;")]
    [InlineData("select id, abs(coalesce(n / 100.0, 0) + 1)::int as x from e;")]
    [InlineData("select id from e where n / 100.0 + 1 > 2 order by id;")]
    [InlineData("select x + 1 as y from (select n / 100.0 as x from e) q;")]
    public void OneCauseIsReportedOnce(string sql) =>
        Assert.Single(Run(sql, SqlFileKind.Query, new SqliteTranslationOptions()).Diagnostics);

    [Fact]
    public void AnInexactDivisionIsTheOnlyReportedCause() =>
        Assert.Equal("arithmetic '/' on numeric(p, s)", Assert.Single(Run("select sum(n * a * (1 + b / 100)) as x from e;", SqlFileKind.Query).Diagnostics).Construct);

    [Fact]
    public void TwoCausesAreBothReported() =>
        Assert.Equal(2, Run("select n / 100.0 + 1 as x, m % 1.5 + 1 as y from e;", SqlFileKind.Query, new SqliteTranslationOptions()).Diagnostics.Count);

    [Theory]
    [InlineData("select left(md5(s), -2) as x from words;", 2)]
    [InlineData("select id from words where coalesce(md5(s), 'x') like s;", 2)]
    [InlineData("select substring(md5(s) from 'a.c') as x from words;", 2)]
    [InlineData("select date_trunc('week2', md5(s)) as x from words;", 2)]
    [InlineData("select date_trunc('week', md5(s)) as x from words;", 1)]
    [InlineData("select upper(md5(s)) as x from words;", 1)]
    [InlineData("select id from words where md5(s) like 'a%';", 1)]
    [InlineData("select -abs(md5(s)) || 'x' as x from words;", 1)]
    [InlineData("select id from words where coalesce(md5(s), 'x') > 'a';", 1)]
    public void ARefusedOperandHidesOnlyItsUnknownType(string sql, int causes) =>
        Assert.Equal(causes, Run("create table words (id int primary key, s text); " + sql, SqlFileKind.Query).Diagnostics.Count);

    [Theory]
    [InlineData("select g, k from (select m as g, count(*) as k, sum(n)::int / sum(m)::int as x from e group by m) q;", false)]
    [InlineData("select g, x from (select m as g, count(*) as k, sum(n)::int / sum(m)::int as x from e group by m) q;", true)]
    public void AColumnThatNobodyReadsHasNoCheck(string sql, bool hasCheck) =>
        Assert.Equal(hasCheck, Translate(sql).Contains("division by zero", StringComparison.Ordinal));

    [Fact]
    public void ABranchWithAFullJoinBecomesASubquery()
    {
        const string Union = "select e.id from e union all select e.id from e full join e f on f.id = e.id";

        Assert.Contains("UNION ALL SELECT * FROM (", Translate($"select id from ({Union}) z where id > 1;"), StringComparison.Ordinal);
    }

    private static SqliteTranslationOptions Options => new() { AllowApproximateNumeric = true };

    private static string Translate(string sql)
    {
        var output = Run(sql, SqlFileKind.Query);
        Assert.Empty(output.Diagnostics.Select(static d => d.Format()));
        return output.RenderedBody!;
    }

    private static SqlTranslationDiagnostic Refuse(string sql) => Run(sql, SqlFileKind.Query).Diagnostics[0];

    private static SqlTargetOutput Run(string sql, SqlFileKind kind, SqliteTranslationOptions? options = null) =>
        new SqliteTranslationTarget(options ?? Options).TranslateAll(
        [
            SqliteTranslationTargetTests.Parse("20260101000001_a.sql", SqlFileKind.Migration, Schema),
            SqliteTranslationTargetTests.Parse(kind == SqlFileKind.Query ? "q.sql" : "20260101000002_b.sql", kind, sql),
        ])[1];
}
