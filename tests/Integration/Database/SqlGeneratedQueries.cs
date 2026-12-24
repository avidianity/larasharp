namespace Larasharp.Tests.Integration.Database;

/// <summary>
/// Combines aggregates, wrappers and containers, and sort keys with shadowing aliases, so that every place
/// where a value type or a name can be lost is checked against PostgreSQL.
/// </summary>
internal static class SqlGeneratedQueries
{
    internal const string Schema = """
        create table sales (id int primary key, "Region" int, qty int, amount bigint, price double precision, "Label" text collate "C");
        insert into sales values
            (1, 1, 1, 3, 1.5, 'b'), (2, 1, 4, 7, 2.25, 'a'), (3, 2, -5, 11, -0.75, 'D'), (4, 2, 8, -4, 10.5, 'c'),
            (5, 3, 2, 5000000000, 0.125, null), (6, 3, null, null, null, 'e'), (7, null, 3, 2, 4.5, 'b');
        create table sink (id int primary key, n int, b bigint);
        """;

    private static readonly (string Key, string Sql)[] Aggregates =
    [
        ("sum_int", "sum(qty)"),
        ("sum_bigint", "sum(amount)"),
        ("sum_small_bigint", "sum(amount) filter (where id < 5)"),
        ("sum_double", "sum(price)"),
        ("avg_int", "avg(qty)"),
        ("avg_bigint", "avg(amount)"),
        ("avg_double", "avg(price)"),
        ("max_int", "max(qty)"),
        ("min_bigint", "min(amount)"),
        ("count", "count(amount)"),
        ("max_text", "max(\"Label\")"),
    ];

    private static readonly (string Key, string Format)[] Wrappers =
    [
        ("plain", "{0}"),
        ("to_int", "({0})::int"),
        ("to_bigint", "({0})::bigint"),
        ("to_double", "({0})::double precision"),
        ("to_text", "({0})::text"),
        ("coalesce", "coalesce({0}, 0)"),
        ("coalesce_halved", "coalesce({0}, 0) / 2"),
        ("case", "case when 1 = 1 then {0} end"),
        ("case_halved", "case when 1 = 1 then {0} else 0 end / 2"),
        ("nullif", "nullif({0}, 1)"),
        ("greatest", "greatest({0}, 0)"),
        ("least_halved", "least({0}, 100) / 3"),
        ("negated", "-({0})"),
        ("abs", "abs({0})"),
        ("abs_halved", "abs({0}) / 2"),
        ("halved", "({0}) / 2"),
        ("doubled", "({0}) * 2"),
        ("incremented", "({0}) + 1"),
        ("decremented", "({0}) - 1"),
        ("remainder", "({0}) % 2"),
        ("compared", "({0}) > 2"),
        ("equal", "({0}) = 13"),
        ("floor", "floor({0})"),
        ("to_int_halved", "({0})::int / 2"),
        ("to_bigint_halved", "({0})::bigint / 2"),
        ("to_double_halved", "({0})::double precision / 2"),
        ("is_null", "({0}) is null"),
        ("max_text", "greatest({0}, 'c')"),
    ];

    private static readonly (string Key, Func<string, string, string> Build)[] Containers =
    [
        ("direct", static (aggregate, wrapper) => $"select {Wrap(wrapper, aggregate)} as x from sales;"),
        ("unnamed", static (aggregate, wrapper) => $"select {Wrap(wrapper, aggregate)} from sales;"),
        ("derived", static (aggregate, wrapper) => $"select {Wrap(wrapper, "q.v")} as x from (select {aggregate} as v from sales) q;"),
        ("derived_star", static (aggregate, wrapper) => $"select {Wrap(wrapper, "\"V\"")} as x from (select * from (select {aggregate} as \"V\" from sales) a) q;"),
        ("cte", static (aggregate, wrapper) => $"with c as (select \"Region\" as g, {aggregate} as v from sales group by \"Region\") select g, {Wrap(wrapper, "v")} as x from c order by g;"),
        ("union", static (aggregate, wrapper) => $"select k, {Wrap(wrapper, "v")} as x from (select 1 as k, {aggregate} as v from sales where id < 4 union all select 2, {aggregate} from sales where id > 3) q order by k;"),
        ("scalar", static (aggregate, wrapper) => $"select {Wrap(wrapper, $"(select {aggregate} from sales)")} as x;"),
        ("grouped", static (aggregate, wrapper) => $"select \"Region\" as g, {Wrap(wrapper, aggregate)} as x from sales group by g order by g;"),
        ("having", static (aggregate, wrapper) => $"select \"Region\" from sales group by \"Region\" having {Wrap(wrapper, aggregate)} is not null order by \"Region\";"),
        ("window", static (aggregate, wrapper) => $"select id, {Wrap(wrapper, $"{aggregate} over (partition by \"Region\" order by id)")} as x from sales order by id;"),
        ("sorted", static (aggregate, wrapper) => $"select \"Region\" as x from sales group by \"Region\" order by {Wrap(wrapper, aggregate)}, x;"),
        ("insert_int", static (aggregate, wrapper) => $"insert into sink (id, n) select 1, {Wrap(wrapper, aggregate)} from sales where id < 5 returning n;"),
        ("insert_bigint", static (aggregate, wrapper) => $"insert into sink (id, b) select 1, {Wrap(wrapper, aggregate)} from sales returning b;"),
    ];

    private static readonly (string Key, string Sql)[] Projections =
    [
        ("negated_qty", "-qty as qty"),
        ("id_as_qty", "id as qty"),
        ("qty_as_id", "qty as id"),
        ("mixed_case_alias", "-qty as \"Qty\""),
        ("qty_as_region", "qty as \"Region\""),
        ("mixed_case_column", "\"Label\""),
        ("label_alias", "id as \"Label\""),
        ("amount", "amount as total"),
        ("unnamed", "qty + 1"),
    ];

    private static readonly string[] SortKeys =
        ["1", "2", "qty", "id", "\"Qty\"", "\"Region\"", "\"Label\"", "total", "sales.qty", "qty + 0", "-id", "abs(qty)", "label"];

    private static readonly (string Key, string Suffix)[] Directions =
    [
        ("asc", string.Empty),
        ("desc", " desc"),
        ("desc_nulls_last", " desc nulls last"),
    ];

    private static readonly (string Key, Func<string, string, string> Build)[] SortContainers =
    [
        ("select", static (projection, sort) => $"select \"Region\" as r, {projection} from sales order by {sort}, sales.id;"),
        ("select_limit", static (projection, sort) => $"select \"Region\" as r, {projection} from sales order by {sort}, sales.id limit 3 offset 1;"),
        ("distinct_on_column", static (projection, sort) => $"select distinct on (sales.\"Region\") \"Region\" as r, {projection} from sales order by sales.\"Region\", {sort}, sales.id;"),
        ("distinct_on_position", static (projection, sort) => $"select distinct on (1) \"Region\" as r, {projection} from sales order by 1, {sort}, sales.id;"),
        ("distinct_on_alias", static (projection, sort) => $"select distinct on (r) \"Region\" as r, {projection} from sales order by r desc, {sort}, sales.id limit 2;"),
        ("window", static (projection, sort) => $"select id as k, row_number() over (order by {sort}, sales.id) as n, {projection} from sales order by k;"),
        ("derived", static (projection, sort) => $"select q.* from (select \"Region\" as r, {projection} from sales order by {sort}, sales.id limit 4) q;"),
        ("union", static (projection, sort) => $"select id as r, {projection} from sales where id < 4 union all select id + 100, 0 from sales order by {sort}, 1;"),
        ("grouped", static (projection, sort) => $"select id as r, {projection} from sales group by id order by {sort}, sales.id;"),
    ];

    internal static IEnumerable<(string Name, string Sql)> Build() =>
        BuildAggregateQueries().Concat(BuildSortQueries());

    private static IEnumerable<(string Name, string Sql)> BuildAggregateQueries() =>
        from container in Containers
        from aggregate in Aggregates
        from wrapper in Wrappers
        select ($"{container.Key}.{aggregate.Key}.{wrapper.Key}", container.Build(aggregate.Sql, wrapper.Format));

    private static IEnumerable<(string Name, string Sql)> BuildSortQueries() =>
        from container in SortContainers
        from projection in Projections
        from sortKey in SortKeys
        from direction in Directions
        select ($"sort_{container.Key}.{projection.Key}.{sortKey}.{direction.Key}", container.Build(projection.Sql, sortKey + direction.Suffix));

    private static string Wrap(string wrapper, string expression) =>
        wrapper.Replace("{0}", expression, StringComparison.Ordinal);
}
