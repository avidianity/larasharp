namespace Larasharp.Tests.Integration.Database;

/// <summary>Builds filters over set operations whose branches have joins. SQLite 3.53.4 returns wrong rows for some of them without a <c>LIMIT</c>.</summary>
internal static class SqlUnionQueries
{
    private static readonly (string Key, string Sql)[] Branches =
    [
        ("plain", "select id, n as v from t"),
        ("where", "select id, n as v from t where id in (select id from o where w > 0)"),
        ("join", "select t.id, t.n as v from t join o on o.g = t.g"),
        ("left", "select t.id, o.w as v from t left join o on o.g = t.g"),
        ("full", "select t.id, o.w as v from t full join o on o.id = t.id"),
        ("right", "select o.id, t.m as v from t right join o on o.id = t.id and t.n > 1"),
        ("full_using", "select id, w as v from t full join o using (id)"),
        ("grouped", "select t.g as id, max(o.w) as v from t full join o on o.id = t.id group by t.g"),
        ("subquery", "select id, v from (select t.id, o.w as v from t full join o on o.id = t.id) q"),
        ("quotient", "select t.id, t.n / t.m as v from t join o on o.g = t.g where t.m <> 0"),
    ];

    private static readonly (string Key, string Format)[] Operations =
    [
        ("all", "{0} union all {1}"),
        ("distinct", "{0} union {1}"),
        ("except", "{0} except {1}"),
        ("first", "({0} union all {1}) union all select id, w from o"),
        ("last", "select id, w as v from o union all ({0} union all {1})"),
        ("mixed", "({0} union all {1}) union select id, w from o"),
        ("sorted", "{0} union all {1} order by 1, 2 limit 6"),
    ];

    private static readonly (string Key, string Sql)[] Readers =
    [
        ("all", "select id, v from {0} order by id, v;"),
        ("not_null", "select id, v from {0} where v is not null order by id, v;"),
        ("equal", "select id, v from {0} where v = 0 order by id, v;"),
        ("either", "select id, v from {0} where v is null or id > 3 order by id, v;"),
        ("key", "select id from {0} where id > 2 order by id;"),
        ("join", "select z.id, z.v, t.g from {0} join t on t.id = z.id where z.v is not null order by z.id, z.v, t.g;"),
        ("left_join", "select t.id, z.v from t left join {0} on t.id = z.id and z.v > 0 order by t.id, z.v;"),
        ("sum", "select sum(v) as s, count(*) as k from {0} where v is null or v > 1;"),
        ("divide", "select id, 100 / v as x from {0} where v <> 0 order by id, x;"),
        ("nested", "select id, v from (select id, v from {0} where id < 9) y where v is not null order by id, v;"),
    ];

    /// <summary>Puts the set operation <c>{0}</c> before the reader <c>{1}</c>, which calls it <c>z</c>.</summary>
    private static readonly (string Key, string Format)[] Layers =
    [
        ("subquery", "{1}"),
        ("cte", "with z as ({0}) {1}"),
        ("view", "create view z as {0}; {1}"),
        ("recursive", "with recursive z as ({0}) {1}"),
    ];

    internal static IEnumerable<SqlGeneratedCase> Build() =>
        from left in Branches
        from right in Branches
        from operation in Operations
        let union = operation.Format.Replace("{0}", left.Sql, StringComparison.Ordinal).Replace("{1}", right.Sql, StringComparison.Ordinal)
        from reader in Readers
        from layer in Layers
        select new SqlGeneratedCase(
            $"{left.Key}.{operation.Key}.{right.Key}.{reader.Key}.{layer.Key}",
            layer.Format
                .Replace("{0}", union, StringComparison.Ordinal)
                .Replace("{1}", reader.Sql.Replace("{0}", layer.Key == "subquery" ? $"({union}) z" : "z", StringComparison.Ordinal), StringComparison.Ordinal),
            IsReordered: false);
}
