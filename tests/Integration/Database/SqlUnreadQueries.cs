namespace Larasharp.Tests.Integration.Database;

/// <summary>Builds queries over a relation with a column <c>x</c> that fails for some rows. Most of them never read that column. PostgreSQL computes it for a CTE that the reader <c>twice</c> reads.</summary>
internal static class SqlUnreadQueries
{
    private const string Quotient = "(sum(n) * 100)::int / sum(m)::int";

    /// <summary>The relation, with a key <c>g</c>, a harmless value <c>k</c> and the value <c>x</c>.</summary>
    private static readonly (string Key, string Sql)[] Relations =
    [
        ("grouped", $"select g, count(*)::int as k, {Quotient} as x from t group by g"),
        ("money", "select g, count(*)::int as k, round(sum(a) / sum(b), 2) as x from t group by g"),
        ("numeric", "select g, count(*)::int as k, sum(n) * 100 / sum(m) as x from t group by g"),
        ("having", $"select g, count(*)::int as k, {Quotient} as x from t group by g having count(*) > 0 and sum(n) < 100000"),
        ("cast", "select g, count(*)::int as k, sum(n)::smallint as x from t group by g"),
        ("total", $"select 1 as g, count(*)::int as k, {Quotient} as x from t where m = 0"),
        ("row_number", "select id as g, row_number() over (order by id)::int as k, n / m as x from t"),
        ("window_value", "select id as g, n as k, sum(n / m) over (partition by g) as x from t"),
        ("rows", "select id as g, n as k, n / m as x from t"),
        ("filtered", "select id as g, n as k, 100 / n as x from t where m > 0"),
        ("limited", "select id as g, n as k, n / m as x from t order by id limit 7"),
        ("sorted", "select id as g, n as k, n / m as x from t order by x limit 7"),
        ("distinct", "select distinct g, n as k, n / m as x from t"),
        ("grouped_value", "select g, n / m as x, count(*)::int as k from t group by g, x"),
        ("union_all", $"select g, count(*)::int as k, {Quotient} as x from t group by g union all select id, w, 10 / w from o"),
        ("union_types", "select g, count(*)::int as k, sum(n)::int / sum(m)::int as x from t group by g union all select id, w, (10 / w)::bigint from o"),
        ("union_sorted", $"select g, count(*)::int as k, {Quotient} as x from t group by g union all select id, w, 10 / w from o order by g limit 9"),
        ("union", $"select g, count(*)::int as k, {Quotient} as x from t group by g union select id, w, 10 / w from o"),
        ("outer_union", "select t.g, t.id as k, t.n / t.m as x from t join o on o.g = t.g union all select o.g, o.id, 10 / o.w from t full join o on o.id = t.id"),
        ("nested", $"select g, k, x + 1 as x from (select g, count(*)::int as k, {Quotient} as x from t group by g) q"),
        ("nested_star", $"select * from (select g, count(*)::int as k, {Quotient} as x from t group by g) q"),
        ("joined", $"select t.g, q.k, q.x from t join (select g, count(*)::int as k, {Quotient} as x from t group by g) q on q.g = t.g"),
    ];

    /// <summary>The queries over the relation, one in each line after its key.</summary>
    private static readonly (string Key, string Sql)[] Readers = """
        key: select g from {0} order by g;
        two: select g, k from {0} order by g, k;
        count: select count(*) as v from {0};
        value: select g, x from {0} order by g, x;
        star: select * from {0} order by g, k;
        filter: select k from {0} where g < 3 order by k;
        filter_value: select g from {0} where x > 1 order by g;
        filter_harmless: select g, x from {0} where g <> 2 and k > 1 order by g, x;
        sort_value: select g from {0} order by x, g;
        group_value: select count(*) as v from {0} group by x order by v;
        sum: select g, sum(k) as v from {0} group by g order by g;
        sum_value: select sum(x) as v from {0};
        distinct: select distinct k from {0} order by k;
        join: select o.id, r.k from o join {0} on r.g = o.g order by o.id, r.k;
        join_value: select o.id, r.x from o join {0} on r.g = o.g order by o.id, r.x;
        join_using: select o.id, r.k from o join {0} using (g) order by o.id, r.k;
        join_using_value: select z.id from (select id, id as x from o) z join {0} using (x) order by z.id;
        left_join: select o.id, r.k from o left join {0} on r.g = o.g order by o.id, r.k;
        full_join: select o.id, r.k from o full join {0} on r.g = o.g order by o.id, r.k;
        in: select id from o where g in (select g from {0}) order by id;
        exists: select id from o where exists (select 1 from {0} where r.g = o.g) order by id;
        scalar: select id, (select max(k) from {0} where r.g = o.g) as v from o order by id;
        scalar_value: select id, (select max(x) from {0} where r.g = o.g) as v from o order by id;
        window: select g, row_number() over (order by g, k) as v from {0} order by g, v;
        nested_star: select g from (select * from {0}) z order by g;
        nested_value: select g from (select g, x + 1 as y from {0}) z order by g;
        nested_group: select g from (select g, max(x) as y from {0} group by g) z order by g;
        nested_read: select y from (select g, x + 1 as y from {0}) z order by y;
        unnamed_level: select g from (select g, row_number() over (order by g, k) as v, x from {0}) z where v < 4 order by g;
        case: select g, case when k > 100 then x end as v from {0} order by g, k;
        union: select g from {0} union all select id from o order by g;
        twice: select a.g, b.k from {0:a} join {0:b} on a.g = b.g order by a.g, b.k;
        twice_value: select a.g, b.x from {0:a} join {0:b} on a.g = b.g order by a.g, b.x;
        """.Split('\n').Select(static line => (line[..line.IndexOf(':', StringComparison.Ordinal)], line[(line.IndexOf(' ', StringComparison.Ordinal) + 1)..])).ToArray();

    /// <summary>Puts the relation <c>{0}</c> before the reader <c>{1}</c>, which calls it <c>r</c>.</summary>
    private static readonly (string Key, string Format)[] Layers =
    [
        ("subquery", "{1}"),
        ("cte", "with r as ({0}) {1}"),
        ("materialized", "with r as materialized ({0}) {1}"),
        ("view", "create view r as {0}; {1}"),
        ("view_of_view", "create view q0 as {0}; create view r as select g, k, x from q0; {1}"),
        ("cte_of_view", "create view q0 as {0}; with r as (select * from q0) {1}"),
        ("renamed_columns", "with r (g, k, x) as (select g as c1, k as c2, x as c3 from ({0}) q) {1}"),
    ];

    internal static IEnumerable<SqlGeneratedCase> Build() =>
        from relation in Relations
        from reader in Readers
        from layer in Layers
        where IsPortable(relation.Key, reader.Key, layer.Key)
        let source = layer.Key == "subquery" ? $"({relation.Sql})" : "r"
        select new SqlGeneratedCase(
            $"{relation.Key}.{reader.Key}.{layer.Key}",
            layer.Format.Replace("{0}", relation.Sql, StringComparison.Ordinal).Replace("{1}", NameSources(reader.Sql, source), StringComparison.Ordinal),
            IsReordered: reader.Key == "twice");

    /// <summary>Leaves out the statements that the translator refuses for another reason: a view of <c>select *</c>, and a join of an integer and a decimal.</summary>
    private static bool IsPortable(string relation, string reader, string layer) =>
        !(relation == "nested_star" && layer.Contains("view", StringComparison.Ordinal)) && !(relation == "money" && reader == "join_using_value");

    private static string NameSources(string reader, string source) =>
        reader
            .Replace("{0:a}", $"{source} a", StringComparison.Ordinal)
            .Replace("{0:b}", $"{source} b", StringComparison.Ordinal)
            .Replace("{0}", source == "r" ? "r" : $"{source} r", StringComparison.Ordinal);
}
