using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Targets;
using Xunit;

namespace Larasharp.Tests.Unit.Database.Translation;

/// <summary>Checks how <c>numeric(p, s)</c> columns are declared and which constructs on them are refused.</summary>
public sealed class SqliteExactNumericTests
{
    private const string Table = "create table t (id int primary key, n int not null, b bigint not null, d double precision, u numeric, a numeric(12, 2), c decimal(5, 3), z numeric(15));\n";

    [Theory]
    [InlineData("create table t (a numeric(12, 2));")]
    [InlineData("create table t (a decimal(5));")]
    public void WithoutTheOptionTheErrorNamesIt(string sql)
    {
        ArgumentNullException.ThrowIfNull(sql);

        var diagnostic = Assert.Single(Run(new SqliteTranslationTarget(), sql).Diagnostics);

        Assert.Contains("SqliteTranslationOptions.AllowApproximateNumeric", diagnostic.Suggestion, StringComparison.Ordinal);
        Assert.Contains("numeric(p, s)", diagnostic.Suggestion, StringComparison.Ordinal);
    }

    [Fact]
    public void TheColumnCheckRefusesMoreDecimalsAndMoreDigits()
    {
        var body = Translate(Table);

        Assert.Contains("CHECK ((\"a\" IS NULL OR (typeof(\"a\") IN ('integer', 'real') AND round(\"a\" * 100.0) / 100.0 = \"a\" AND abs(\"a\") < 10000000000.0)))", body, StringComparison.Ordinal);
        Assert.Contains("round(\"c\" * 1000.0) / 1000.0 = \"c\" AND abs(\"c\") < 100.0", body, StringComparison.Ordinal);
        Assert.Contains("round(\"z\") = \"z\" AND abs(\"z\") < 1000000000000000.0", body, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("numeric(16, 2)")]
    [InlineData("numeric(5, 6)")]
    [InlineData("numeric(5, -1)")]
    public void ATypeThatADoubleCannotHoldIsRefused(string type) =>
        Assert.Contains("15 digits", Refuse($"create table x (a {type});").Reason, StringComparison.Ordinal);

    [Theory]
    [InlineData("a", "numeric(14, 4)")]
    [InlineData("a", "numeric(12, 2)")]
    public void AlterTypeAcceptsATypeThatKeepsEveryValue(string column, string target) =>
        Assert.Contains($"\"{column}\" NUMERIC", Translate($"{Table}alter table t alter column {column} type {target};"), StringComparison.Ordinal);

    [Theory]
    [InlineData("a", "numeric(12, 3)")]
    [InlineData("a", "numeric(12, 1)")]
    [InlineData("n", "numeric(12, 2)")]
    [InlineData("a", "numeric")]
    public void AlterTypeRefusesATypeThatCanLoseDigits(string column, string target) =>
        Refuse($"{Table}alter table t alter column {column} type {target};");

    [Theory]
    [InlineData("alter table t add column e numeric(8, 2) not null default 1.005;", "DEFAULT (1.01)")]
    [InlineData("alter table t alter column a set default -0.005;", "DEFAULT ((-0.01))")]
    [InlineData("alter table t add column e numeric(8, 2) not null default '2.5';", "DEFAULT (2.5)")]
    [InlineData("alter table t add column e numeric(8, 2) not null default 3;", "DEFAULT 3")]
    public void DefaultsAreRoundedAsPostgresDoes(string sql, string expected) =>
        Assert.Contains(expected, Translate(Table + sql), StringComparison.Ordinal);

    [Theory]
    [InlineData("select a from t;", "\"a\"")]
    [InlineData("select a > 0.5 and a < b and a = d from t;", "\"d\"")]
    [InlineData("select a::double precision, a::int, a::bigint, a::smallint, n::numeric(9, 2), 1.005::numeric(5, 2), '1.005'::numeric(5, 2), b::numeric(12, 1) from t;", "AS")]
    [InlineData("select a + d, a * d, a - c, a * n, a + 1, 1.5 * n, -a, +a from t;", "round(")]
    [InlineData("select round(a / 3, 2), (a / c)::numeric(12, 2), round(avg(a), 2), round(avg(n), 1), sum(a), sum(distinct c), sum(c) filter (where n > 1) from t group by a, c;", "SUM(")]
    [InlineData("select floor(a), ceil(a), sign(a), abs(a), round(a), round(a, 1), round(a, 5), floor(n) from t;", "abs(")]
    [InlineData("select a + @p, coalesce(@p, a), a = @p, @q::numeric(5, 2) from t;", "@p")]
    [InlineData("select case when n > 0 then a else c end, coalesce(a, 0), greatest(a, c), nullif(a, 0) from t;", "CASE")]
    [InlineData("update t set a = c, c = null, z = @p, n = a;", "UPDATE")]
    [InlineData("insert into t (id, n, b, a) values (1, 1, 1, 2.5), (2, 1, 1, default);", "INSERT")]
    [InlineData("select a from t union all select c from t union all select 1 from t;", "UNION ALL")]
    public void SupportedConstructsAreTranslated(string sql, string expected) =>
        Assert.Contains(expected, Translate(Table + sql), StringComparison.OrdinalIgnoreCase);

    [Theory]
    [InlineData("select a / 2 from t;")]
    [InlineData("select a % 2 from t;")]
    [InlineData("select a / c from t;")]
    [InlineData("select avg(a) from t;")]
    [InlineData("select a::text from t;")]
    [InlineData("select a || 'x' from t;")]
    [InlineData("select a + u from t;")]
    [InlineData("select a > u from t;")]
    [InlineData("select u::numeric(5, 2) from t;")]
    [InlineData("select round(u, 2) from t;")]
    [InlineData("select round(d, 2) from t;")]
    [InlineData("select round(a, n) from t;")]
    [InlineData("select round(a, -1) from t;")]
    [InlineData("select round(a, 1, 2) from t;")]
    [InlineData("select a * @p from t;")]
    [InlineData("select a * c * c * c * c * c from t;")]
    [InlineData("select a + 1e3 from t;")]
    [InlineData("select a + 'x' from t;")]
    [InlineData("select a::boolean from t;")]
    [InlineData("select a = true from t;")]
    [InlineData("select d::numeric(5, 2) from t;")]
    [InlineData("select 1234.5::numeric(5, 2) from t;")]
    [InlineData("select '1e2'::numeric(5, 2) from t;")]
    [InlineData("select a = any(@p) from t;")]
    [InlineData("select round(a / 3, n) from t;")]
    [InlineData("select round(d / 3, 2) from t;")]
    [InlineData("select sum(a) / count(*) from t;")]
    [InlineData("update t set a = 10000000000;")]
    [InlineData("update t set a = d;")]
    [InlineData("alter table t add column e numeric(5, 2) default 1000;")]
    [InlineData("alter table t add column e numeric(5, 2) default 'abc';")]
    public void ConstructsWithoutAnExactTranslationAreRefused(string sql) => Refuse(Table + sql);

    private static SqliteTranslationTarget ExactTarget => new(new SqliteTranslationOptions { AllowApproximateNumeric = true });

    private static SqlTranslationDiagnostic Refuse(string sql)
    {
        var output = Run(ExactTarget, sql);
        Assert.False(output.Succeeded, output.RenderedBody);
        return output.Diagnostics[0];
    }

    private static string Translate(string sql)
    {
        var output = Run(ExactTarget, sql);
        Assert.True(output.Succeeded, string.Join('\n', output.Diagnostics));
        return output.RenderedBody!;
    }

    private static SqlTargetOutput Run(SqliteTranslationTarget target, string sql)
    {
        var isQuery = sql.LastIndexOf("select ", StringComparison.Ordinal) > sql.LastIndexOf(");\n", StringComparison.Ordinal)
            || sql.Contains("update ", StringComparison.Ordinal) || sql.Contains("insert ", StringComparison.Ordinal);
        if (!isQuery)
            return Assert.Single(target.TranslateAll([SqliteTranslationTargetTests.Parse("20260101000001_t.sql", SqlFileKind.Migration, sql)]));
        return target.TranslateAll(
        [
            SqliteTranslationTargetTests.Parse("20260101000001_t.sql", SqlFileKind.Migration, Table),
            SqliteTranslationTargetTests.Parse("t/read.sql", SqlFileKind.Query, sql[Table.Length..]),
        ])[1];
    }
}
