namespace Larasharp.Tests.Integration.Database;

/// <summary>
/// Builds queries of three layers: totals or rows, a value that can fail and the condition that excludes these rows, and a report over that value.
/// Each layer is a common table expression, a subquery or a view.
/// </summary>
internal static class SqlLayeredQueries
{
    /// <summary>Distance between two selected combinations. It shares no factor with the size of any list, so each pair of choices occurs.</summary>
    private const int Stride = 7;

    internal const string Schema = """
        create table t (id int primary key, g int, n int, m int, a numeric(12, 2), b numeric(12, 2));
        create table o (id int primary key, g int, w int);
        insert into t values
            (1, 1, 6, 3, 60.50, 30.25), (2, 1, 5, 1, 10.00, 2.50), (3, 2, 4, 0, 40.00, 0), (4, 2, 1, 0, 0.99, 0),
            (5, 3, 7, 2, 70.10, 69.90), (6, 3, 1, 2, 1.00, 0.10), (7, 4, 0, 0, 0, 0), (8, 5, null, null, null, null),
            (9, 6, 90000, 1, 90000, 1), (10, 7, 3, 9, 3, 9.99);
        insert into o values (1, 1, 1), (2, 1, 0), (3, 2, 5), (4, 3, null), (5, 6, 2), (6, 99, 1);
        """;

    /// <summary>The first layer: a key <c>g</c>, a dividend <c>p</c> and a divisor <c>q</c>.</summary>
    private static readonly (string Key, string Sql, bool IsInteger)[] Totals =
    [
        ("sum_int", "select g, sum(n)::int as p, sum(m)::int as q from t group by g", true),
        ("sum_bigint", "select g, sum(n) as p, sum(m) as q from t group by g", true),
        ("sum_money", "select g, sum(a) as p, sum(b) as q from t group by g", false),
        ("average", "select g, round(avg(a), 2) as p, round(avg(b), 2) as q from t group by g", false),
        ("counts", "select g, count(*)::int as p, count(*) filter (where m > 0)::int as q from t group by g", true),
        ("having", "select g, sum(n)::int as p, max(m) as q from t group by g having count(*) > 0", true),
        ("rows", "select id as g, n as p, m as q from t", true),
        ("money_rows", "select id as g, a as p, b as q from t where id < 10", false),
        ("distinct", "select distinct g, n::smallint as p, m as q from t where n < 30000", true),
        ("limited", "select id as g, n as p, m as q from t order by id limit 7", true),
        ("union", "select g, sum(n)::int as p, sum(m)::int as q from t where g < 4 group by g union all select id + 10, w, w - 1 from o", true),
        ("window", "select id as g, sum(n) over (partition by g)::int as p, sum(m) over (partition by g)::int as q from t", true),
        ("joined", "select t.g, sum(t.n)::int as p, sum(o.w)::int as q from t join o on o.g = t.g group by t.g", true),
    ];

    /// <summary>The condition of the second layer. The last one lets a zero through, and PostgreSQL may run the two before the last filter of the report later.</summary>
    private static readonly (string Key, string Sql)[] Conditions =
    [
        ("positive", "q > 0"), ("nonzero", "q <> 0"), ("reversed", "0 < q"), ("not_null", "q is not null and q <> 0"), ("both", "p > 0 and q > 0"),
        ("list", "q in (1, 2, 3, 4, 9)"), ("between", "q between 1 and 100"), ("not", "not (q = 0)"), ("quotient", "q > 0 and (p / q)::int >= 0"), ("none", "g > 0"),
    ];

    private static readonly (string Key, string Sql)[] MoneyConditions =
        [.. Conditions.Select(static c => (c.Key, c.Sql.Replace("(p / q)::int", "round(p / q, 1)", StringComparison.Ordinal)))];

    private static readonly string[] ReorderedConditions = ["none", "quotient", "list"];
    private static readonly string[] LazyWindows = ["lag", "lag_filter", "lead", "first_value", "last_value"];

    private static readonly (string Key, string Sql)[] IntegerValues =
    [
        ("quotient", "p / q"), ("percent", "p * 100 / q"), ("remainder", "p % q"), ("change", "(p - q) * 100 / q"),
        ("rounded", "round(p::numeric(12, 2) / q, 2)"), ("small", "(p / q)::int"), ("nullif", "p / nullif(q, 0)"), ("case", "case when q > 0 then p / q else -1 end"),
        ("two", "p / q + 100 / q"),
    ];

    private static readonly (string Key, string Sql)[] MoneyValues =
    [
        ("quotient", "round(p / q, 2)"), ("margin", "round((p - q) * 100 / q, 1)"), ("integer", "round(p / q)::int"),
        ("nullif", "round(p / nullif(q, 0), 2)"), ("case", "case when q > 0 then round(p / q, 2) else -1 end"),
    ];

    /// <summary>The report over the key <c>g</c> and the value <c>x</c> of <c>r</c>, and the totals <c>s</c>.</summary>
    private static readonly (string Key, string Sql)[] Reports =
    [
        ("all", "select g, x from r order by g, x;"),
        ("filter", "select g, x from r where x > 1 order by g, x;"),
        ("filter_two", "select g, x from r where x > 1 and g < 6 order by g, x;"),
        ("filter_equal", "select g from r where x = 2 and g = 1 order by g;"),
        ("filter_or", "select g, x from r where x > 100 or g = 1 order by g, x;"),
        ("filter_case", "select g, case when x > 1 then 'high' else 'low' end as v from r where x >= 0 order by g, x;"),
        ("computed", "select g, round(100::numeric(5, 0) / x, 2) as v from r where x > 0 and x < 100 order by g, x;"),
        ("rank", "select g, rank() over (order by x desc) as v from r where x > 0 order by g, v;"),
        ("row_number", "select g, row_number() over (order by x desc, g) as v from r order by g, v;"),
        ("running", "select g, sum(x) over (order by g) as v from r where x > 0 order by g, v;"),
        ("share", "select g, x, sum(x) over () as v from r order by g, x;"),
        ("lag", "select g, lag(x) over (order by g, x) as v from r order by g, x;"),
        ("lag_filter", "select g, x - lag(x, 1, 0) over (order by g, x) as v from r where x > 0 order by g, x;"),
        ("lead", "select g, lead(x, 2) over (order by g, x) as v from r where g < 6 order by g, x;"),
        ("first_value", "select g, first_value(x) over (order by g, x) as v from r where x > 1 order by g, x;"),
        ("last_value", "select g, last_value(x) over (order by g, x) as v from r order by g, x;"),
        ("moving", "select g, max(x) over (order by g, x rows between 1 preceding and current row) as v from r order by g, x;"),
        ("sum", "select sum(x) as v, count(*) as k from r where x > 1;"),
        ("extremes", "select min(x) as low, max(x) as high from r;"),
        ("grouped", "select x, count(*) as k from r where x > 0 group by x having count(*) > 0 order by x;"),
        ("grouped_case", "select g, case when max(x) > 0 then sum(x) else 0 end as v from r group by g order by g;"),
        ("distinct", "select distinct x from r where x > 0 order by x;"),
        ("top", "select g, x from r where x is not null order by x desc, g limit 3;"),
        ("page", "select g, x from r order by g, x limit 2 offset 1;"),
        ("union", "select g, x from r where x > 1 union all select g, x from r where x < 300 order by g, x;"),
        ("union_filter", "select g, x from (select g, x from r union all select g, x from r where g < 3) u where x > 1 order by g, x;"),
        ("join_layers", "select r.g, r.x, s.p from r join s on s.g = r.g where r.x > 1 and s.p > 5 order by r.g, r.x, s.p;"),
        ("join_itself", "select a.g, b.g as h from r a join r b on a.x > b.x where b.x > 1 order by a.g, b.g;"),
        ("join_table", "select r.g, r.x, o.id from r join o on o.g = r.g and o.w > 0 where r.x > 1 order by r.g, r.x, o.id;"),
        ("left_join", "select s.g, r.x from s left join r on r.g = s.g and r.x > 1 order by s.g, r.x;"),
        ("left_join_table", "select o.id, r.x from o left join r on r.g = o.g order by o.id, r.x;"),
        ("in", "select id from o where g in (select g from r where x > 1) order by id;"),
        ("exists", "select id from o where exists (select 1 from r where r.g = o.g and r.x > 1) order by id;"),
        ("scalar", "select id, (select max(x) from r where r.g = o.g) as v from o order by id;"),
    ];

    /// <summary>Puts the totals <c>{0}</c> and the value <c>{1}</c> before the report <c>{2}</c>. A subquery replaces the names <c>r</c> and <c>s</c>.</summary>
    private static readonly (string Key, string Format)[] Layers =
    [
        ("cte", "with s as ({0}), r as ({1}) {2}"),
        ("view", "create view s as {0}; create view r as {1}; {2}"),
        ("view_cte", "create view s as {0}; with r as ({1}) {2}"),
        ("subquery", "with s as ({0}) {2}"),
        ("nested", "create view s as {0}; create view r as select g, x from ({1}) z; {2}"),
    ];

    internal static IEnumerable<SqlGeneratedCase> Build() =>
        BuildAll().Where(static (_, i) => i % Stride == 0);

    private static IEnumerable<SqlGeneratedCase> BuildAll() =>
        from value in BuildValues()
        from report in Reports
        from layer in Layers
        let last = layer.Key == "subquery" ? UseSubquery(report.Sql, value.Sql) : report.Sql
        select new SqlGeneratedCase(
            $"{value.Name}.{report.Key}.{layer.Key}",
            layer.Format.Replace("{0}", value.Totals, StringComparison.Ordinal).Replace("{1}", value.Sql, StringComparison.Ordinal).Replace("{2}", last, StringComparison.Ordinal),
            value.IsReordered,
            value.CanFail && LazyWindows.Contains(report.Key));

    /// <summary>Returns the first two layers, and whether the value can fail in a row that the condition lets through.</summary>
    private static IEnumerable<(string Name, string Totals, string Sql, bool IsReordered, bool CanFail)> BuildValues() =>
        from totals in Totals
        from condition in totals.IsInteger ? Conditions : MoneyConditions
        from value in totals.IsInteger ? IntegerValues : MoneyValues
        select (
            $"{totals.Key}.{condition.Key}.{value.Key}",
            totals.Sql,
            $"select g, {value.Sql} as x from s where {condition.Sql}",
            ReorderedConditions.Contains(condition.Key),
            condition.Key == "none" || (totals.Key, value.Key) is ("sum_bigint", "small"));

    private static string UseSubquery(string report, string layer)
    {
        foreach (var keyword in (string[])["from r", "join r"])
        {
            report = report
                .Replace($"{keyword} a ", $"{keyword[..4]} ({layer}) a ", StringComparison.Ordinal)
                .Replace($"{keyword} b ", $"{keyword[..4]} ({layer}) b ", StringComparison.Ordinal)
                .Replace($"{keyword} ", $"{keyword[..4]} ({layer}) r ", StringComparison.Ordinal)
                .Replace($"{keyword};", $"{keyword[..4]} ({layer}) r;", StringComparison.Ordinal);
        }
        return report;
    }
}
