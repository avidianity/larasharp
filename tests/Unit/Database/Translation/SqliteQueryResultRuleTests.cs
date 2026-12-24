using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Targets;
using Xunit;

namespace Larasharp.Tests.Unit.Database.Translation;

/// <summary>
/// Checks the generated SQL for rules that the PostgreSQL comparison tests proved, so that a change to one of them fails without a PostgreSQL server.
/// </summary>
public sealed class SqliteQueryResultRuleTests
{
    private const string Schema = """
        create table t (id int primary key, n int, b bigint, f double precision, s text);
        create table t2 (id int primary key, tag text);
        """;

    [Theory]
    [InlineData("select sum(b) + 1 from t;", "numeric value exceeds 64-bit integer range")]
    [InlineData("select sum(q.x) + 1 from (select sum(b) as x from t) q;", "numeric value exceeds 64-bit integer range")]
    [InlineData("select sum(b)::int from t;", "integer out of range: ' || coalesce(SUM(\"b\"), 'NULL')")]
    [InlineData("select sum(b)::float8 from t;", "CAST(SUM(\"b\") AS REAL) AS \"sum\"")]
    [InlineData("select sum(b)::bigint / 2 from t;", "(SUM(\"b\") / 2)")]
    [InlineData("select sum(n) + 1 from t;", "SELECT (SUM(\"n\") + 1)")]
    [InlineData("select sum(n) / 2 from t;", "(SUM(\"n\") / 2)")]
    public void SumOfBigintIsNumericAndSumOfIntegerIsBigint(string sql, string expected) => AssertTranslates(sql, expected);

    [Theory]
    [InlineData("select sum(b) / 2 from t;", "arithmetic '/' on numeric")]
    [InlineData("select sum(b) & 1 from t;", "bitwise '&'")]
    [InlineData("select mod(sum(b), 2) from t;", "mod()")]
    [InlineData("select avg(n) + 1 from t;", "arithmetic '+' on numeric")]
    [InlineData("select avg(n)::text from t;", "cast to 'Text'")]
    public void NumericResultsThatSqliteCannotCalculateExactlyAreRefused(string sql, string construct) => AssertRefused(sql, construct);

    [Theory]
    [InlineData("select avg(n)::bigint from t;", "CAST(round(AVG(\"n\")) AS INTEGER)")]
    [InlineData("select avg(n)::bigint from t;", "average is too large to round exactly")]
    [InlineData("select avg(n)::int from t;", "NOT BETWEEN -2147483648 AND 2147483647")]
    [InlineData("insert into t (id, n) select 9, avg(n) from t;", "CAST(round(AVG(\"n\")) AS INTEGER)")]
    [InlineData("select avg(n)::float8 from t;", "SELECT AVG(\"n\") AS \"avg\"")]
    public void AnAverageIsRoundedAndCheckedBeforeItBecomesAnInteger(string sql, string expected) => AssertTranslates(sql, expected);

    [Theory]
    [InlineData("select distinct on (1) n, id from t order by 1, 2;", "PARTITION BY \"n\" ORDER BY \"n\" ASC NULLS LAST, \"id\" ASC NULLS LAST")]
    [InlineData("select distinct on (g) n as g, id from t order by g, id;", "PARTITION BY \"n\" ORDER BY \"n\" ASC NULLS LAST, \"id\" ASC NULLS LAST")]
    [InlineData("select distinct on (n) id as n, n as x from t order by n;", "PARTITION BY \"id\" ORDER BY \"id\" ASC NULLS LAST")]
    [InlineData("select distinct on (t.n) id as n from t order by t.n;", "PARTITION BY \"t\".\"n\" ORDER BY \"t\".\"n\" ASC NULLS LAST")]
    [InlineData("select distinct on (n, id) n, id from t order by id, n;", "PARTITION BY \"n\", \"id\" ORDER BY \"id\" ASC NULLS LAST, \"n\" ASC NULLS LAST")]
    public void DistinctOnResolvesPositionsAndOutputNamesBeforeColumns(string sql, string expected) => AssertTranslates(sql, expected);

    [Theory]
    [InlineData("select distinct on (3) n, id from t order by 3;", "DISTINCT ON position 3")]
    [InlineData("select distinct on (0) n, id from t order by n;", "DISTINCT ON position 0")]
    [InlineData("select distinct on (n) id as n from t order by t.n;", "DISTINCT ON without matching ORDER BY")]
    public void DistinctOnRefusesPositionsAndNamesThatDoNotMatch(string sql, string construct) => AssertRefused(sql, construct);

    [Theory]
    [InlineData("select \"Id\" from t;", "column reference 'Id'")]
    [InlineData("select id from t x where \"X\".id = 1;", "column reference 'X.id'")]
    [InlineData("select t.id from t join t2 on t2.\"ID\" = t.id;", "column reference 't2.ID'")]
    [InlineData("select * from \"T\";", "'T'")]
    [InlineData("delete from \"T\";", "'T'")]
    [InlineData("insert into t (\"Id\") values (1);", "column 'Id'")]
    [InlineData("update t set \"N\" = 1;", "column 'N'")]
    public void ANameThatDiffersOnlyByCaseIsRefused(string sql, string construct) => AssertRefused(sql, construct);

    [Fact]
    public void AnUnquotedNameIsFoldedToLowerCase() => AssertTranslates("select T.ID from T;", "SELECT \"t\".\"id\" FROM \"t\"");

    [Theory]
    [InlineData("select id, t2.tag from t full join t2 using (id);", "SELECT \"id\" AS \"id\"")]
    [InlineData("select id from t join t2 using (id);", "SELECT \"id\" AS \"id\"")]
    [InlineData("select id as other from t join t2 using (id);", "SELECT \"id\" AS \"other\"")]
    public void AMergedJoinColumnAlwaysHasAnAlias(string sql, string expected) => AssertTranslates(sql, expected);

    [Theory]
    [InlineData("select count(x) from t2 x;")]
    [InlineData("select x from t2 x;")]
    [InlineData("select id from t2 x where x is not null;")]
    [InlineData("select id from t2 x order by x;")]
    [InlineData("select count(*) from t2 x group by x;")]
    [InlineData("select (select count(x)) from t2 x;")]
    [InlineData("select count(x) from (select 1 as id) x;")]
    [InlineData("insert into t2 as x (id) values (90) returning x;")]
    public void ABareNameThatIsOnlyASourceAliasIsRefused(string sql) => AssertRefused(sql, "whole-row reference 'x'");

    [Theory]
    [InlineData("select count(s) from t s;", "COUNT(\"s\")")]
    [InlineData("select id as x from t x order by x;", "ORDER BY \"x\" ASC NULLS LAST")]
    [InlineData("select n as x, count(*) from t x group by x;", "GROUP BY \"x\"")]
    public void ABareNameThatIsAlsoAColumnOrAnOutputNameStillWorks(string sql, string expected) => AssertTranslates(sql, expected);

    private static void AssertTranslates(string sql, string expected)
    {
        var output = Translate(sql);
        Assert.True(output.Succeeded, string.Join('\n', output.Diagnostics.Select(static d => d.Format())));
        Assert.Contains(expected, output.RenderedBody!, StringComparison.Ordinal);
    }

    private static void AssertRefused(string sql, string construct)
    {
        var output = Translate(sql);
        Assert.False(output.Succeeded, $"Expected a refusal, got: {output.RenderedBody}");
        Assert.Contains(output.Diagnostics, d => d.Format().Contains(construct, StringComparison.Ordinal));
    }

    private static SqlTargetOutput Translate(string sql) => new SqliteTranslationTarget().TranslateAll(
    [
        SqliteTranslationTargetTests.Parse("20260101000001_schema.sql", SqlFileKind.Migration, Schema),
        SqliteTranslationTargetTests.Parse("query.sql", SqlFileKind.Query, sql),
    ])[1];
}
