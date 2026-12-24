namespace Larasharp.Tests.Integration.Database;

/// <summary>
/// Combines an expression that fails for some rows with a condition that excludes these rows, in every place of a statement and in both orders.
/// </summary>
internal static class SqlGuardQueries
{
    private const string Table = """
        (
            id int primary key, grp int, kind text, n int, m int, a numeric(8, 2), b numeric(8, 2), d double precision, ok boolean
        );
        """;

    private const string Rows = """
        (1, 1, 'ratio', 6, 3, 9, 3, 1.5, true), (2, 1, 'plain', 5, 0, 5, 0, 0, false), (3, 1, 'ratio', null, 2, null, 2, 2, true),
        (4, 2, 'ratio', 8, null, 8, null, null, null), (5, 2, 'plain', 40000, 1, 400, 1, 1e10, false), (6, 2, null, null, 0, null, 0, null, true),
        (7, 1, 'ratio', 1, 4, 1, 4, 0.5, null), (8, 1, 'plain', 0, 0, 0, 0, 3, null);
        """;

    /// <summary>The table <c>t</c> has only its primary key, and the indexes of <c>c</c> hold the columns of the failing expressions.</summary>
    internal const string Schema = $"""
        create table t {Table}
        create table c {Table}
        create index c_grp on c (grp, n, m);
        create index c_all on c (n, m, a, b, d, id);
        create table o (id int primary key, t_id int, w int);
        create table s (id int primary key, x boolean);
        insert into t values {Rows}
        insert into c values {Rows}
        insert into o values (1, 1, 1), (2, 2, 0), (3, 2, null), (4, 5, 2), (5, 99, 1);
        insert into s values (1, null), (2, true);
        """;

    private static readonly (string Key, string Guard, string Check)[] Expressions =
    [
        ("quotient", "x.n / x.m > 1", "x.m <> 0"),
        ("remainder", "x.n % x.m = 1", "x.m > 0"),
        ("mod", "mod(x.n, x.m) >= 0", "x.kind = 'ratio'"),
        ("rounded", "round(x.a / x.b, 2) > 1", "x.b <> 0"),
        ("double", "x.n / x.d > 1", "x.d <> 0"),
        ("small", "x.n::smallint > 0", "x.n < 30000"),
        ("rounded_double", "x.d::int > 0", "x.d < 1000"),
        ("digits", "(x.a * 100000000000)::numeric(15, 2) > 0", "x.a < 100"),
        ("between", "1 between 0 and x.n / x.m", "x.m <> 0"),
        ("list", "x.id in (x.grp, x.n / x.m)", "x.m <> 0"),
        ("row", "(x.id, x.n / x.m) = (1, 2)", "x.m <> 0"),
        ("row_order", "(x.id, x.n / x.m) < (2, 2)", "x.m <> 0"),
        ("two", "x.n / x.m > 0 and round(x.a / x.b, 2) > 0", "x.m <> 0"),
    ];

    /// <summary>Combines the failing expression <c>{0}</c> with the check <c>{1}</c>.</summary>
    private static readonly (string Key, string Format)[] Conditions =
    [
        ("alone", "{0}"),
        ("check_first", "{1} and {0}"),
        ("check_last", "{0} and {1}"),
        ("or_first", "not ({1}) or {0}"),
        ("or_last", "{0} or not ({1})"),
        ("not_or", "not (not ({1}) or {0})"),
        ("nested", "(x.ok or ({1} and {0}))"),
        ("nested_and", "x.id < 7 and ({1} and ({0}))"),
        ("three", "{1} and {0} and x.kind = 'ratio'"),
        ("subquery", "exists (select 1 from o where o.t_id = x.id and o.w > 0) and {1} and {0}"),
        ("false", "{0} and false"),
        ("true", "{0} or true"),
        ("constant", "{0} and 1 = 2"),
        ("null", "{1} and {0} and null"),
    ];

    /// <summary>Places where PostgreSQL evaluates the condition in the written order.</summary>
    private static readonly (string Key, string Format)[] ValuePlaces =
    [
        ("value", "select x.id, {0} as v from {1} x order by x.id;"),
        ("coalesce", "select x.id, coalesce({0}, false) as v from {1} x order by x.id;"),
        ("is_true", "select x.id, ({0}) is true as v from {1} x order by x.id;"),
        ("is_null", "select x.id, ({0}) is null as v from {1} x order by x.id;"),
        ("cast", "select x.id, ({0})::int as v from {1} x order by x.id;"),
        ("case", "select x.id, case when {0} then 1 else 2 end as v from {1} x order by x.id;"),
        ("case_result", "select x.id, case when x.id > 1 then {0} end as v from {1} x order by x.id;"),
        ("order_by", "select x.id from {1} x order by ({0}), x.id;"),
        ("group_by", "select ({0}) as v, count(*) as k from {1} x group by ({0}) order by k, v;"),
        ("distinct", "select distinct ({0}) as v from {1} x order by v;"),
        ("bool_or", "select x.grp, bool_or({0}) as v from {1} x group by x.grp order by x.grp;"),
        ("bool_and", "select bool_and({0}) as v from {1} x;"),
        ("filter", "select x.grp, count(*) filter (where {0}) as v from {1} x group by x.grp order by x.grp;"),
        ("window_filter", "select x.id, count(*) filter (where {0}) over (partition by x.grp order by x.id) as v from {1} x order by x.id;"),
        ("window_order", "select x.id, row_number() over (order by ({0}), x.id) as v from {1} x order by x.id;"),
        ("window_partition", "select x.id, count(*) over (partition by ({0})) as v from {1} x order by x.id;"),
        ("scalar", "select o.id, (select {0} from {1} x where x.id = o.t_id) as v from o order by o.id;"),
        ("union", "select x.id, {0} as v from {1} x where x.id < 3 union all select x.id, {0} from {1} x where x.id > 2 order by id;"),
        ("update", "update {1} x set ok = {0}; select x.id, x.ok from {1} x order by x.id;"),
        ("insert", "insert into s (id, x) select x.id + 10, {0} from {1} x; select id, x from s order by id;"),
        ("upsert", "insert into {1} as x (id) values (1), (2), (3), (4), (7) on conflict (id) do update set ok = {0}; select id, ok from {1} order by id;"),
        ("upsert_where", "insert into {1} as x (id) values (1), (2), (3), (4), (7) on conflict (id) do update set ok = null, kind = 'new' where {0}; select id, ok, kind from {1} order by id;"),
        ("view", "create view v as select x.id, {0} as v from {1} x; select id, v from v order by id;"),
        ("generated", "create table z (id int, grp int, kind text, n int, m int, a numeric(8, 2), b numeric(8, 2), d double precision, ok boolean, q boolean generated always as ({0}) stored); insert into z select * from {1}; select id, q from z order by id;"),
        ("check", "create table z (id int, grp int, kind text, n int, m int, a numeric(8, 2), b numeric(8, 2), d double precision, ok boolean, check (({0}) is not null or id > 0)); insert into z select * from {1}; select count(*) as v from z;"),
        ("index", "create index z on {1} (({0})); select count(*) as v from {1};"),
    ];

    /// <summary>Places where PostgreSQL chooses the order of the conditions, and a partial index, where it does not simplify <c>and false</c>.</summary>
    private static readonly (string Key, string Format)[] FilterPlaces =
    [
        ("partial_index", "create index z on {1} (id) where {0}; select count(*) as v from {1};"),
        ("where", "select x.id from {1} x where {0} order by x.id;"),
        ("where_index", "select x.id from {1} x where x.grp = 1 and ({0}) order by x.id;"),
        ("where_list", "select x.id from {1} x where x.id in (1, 3, 7) and ({0}) order by x.id;"),
        ("where_value", "select x.id, {0} as v from {1} x where {0} order by x.id;"),
        ("having", "select x.id from {1} x group by x.id having {0} order by x.id;"),
        ("having_aggregate", "select x.id from {1} x group by x.id having count(*) > 0 and ({0}) order by x.id;"),
        ("join", "select x.id, o.id as o from {1} x join o on o.t_id = x.id and ({0}) order by x.id, o.id;"),
        ("join_where", "select x.id, o.id as o from {1} x join o on o.t_id = x.id where {0} order by x.id, o.id;"),
        ("join_split", "select x.id, o.id as o from o join {1} x on o.t_id = x.id and ({0}) where x.ok order by x.id, o.id;"),
        ("join_using", "select x.id from {1} x join o using (id) where {0} and o.w = 1 order by x.id;"),
        ("cross", "select x.id, o.id as o from {1} x, o where o.t_id = x.id and ({0}) order by x.id, o.id;"),
        ("left_join", "select x.id, o.id as o from {1} x left join o on o.t_id = x.id and ({0}) order by x.id, o.id;"),
        ("left_join_where", "select x.id, o.id as o from {1} x left join o on o.t_id = x.id and ({0}) where x.kind = 'ratio' order by x.id, o.id;"),
        ("left_join_right", "select o.id, x.id as x from o left join {1} x on o.t_id = x.id and ({0}) order by o.id, 2;"),
        ("left_join_filter", "select o.id, x.id as x from o left join {1} x on o.t_id = x.id where {0} order by o.id, 2;"),
        ("right_join", "select o.id, x.id as x from {1} x right join o on o.t_id = x.id and ({0}) order by o.id, 2;"),
        ("full_join", "select o.id, x.id as x from {1} x full join o on o.t_id = x.id where {0} order by o.id, x.id;"),
        ("exists", "select o.id from o where exists (select 1 from {1} x where x.id = o.t_id and ({0})) order by o.id;"),
        ("in", "select o.id from o where o.t_id in (select x.id from {1} x where {0}) order by o.id;"),
        ("derived", "select q.id from (select x.id, x.kind, {0} as v from {1} x) q where q.v and q.kind = 'ratio' order by q.id;"),
        ("derived_unused", "select q.id from (select x.id, {0} as v from {1} x) q order by q.id;"),
        ("derived_filtered", "select q.id, q.v from (select x.id, x.kind, {0} as v from {1} x) q where q.kind = 'ratio' order by q.id;"),
        ("derived_join", "select q.id, o.id as o from o join (select x.id, x.kind, {0} as v from {1} x) q on q.id = o.t_id where q.v and q.kind = 'ratio' order by q.id, o.id;"),
        ("derived_left_join", "select o.id, q.v from o left join (select x.id, x.kind, {0} as v from {1} x) q on q.id = o.t_id and q.kind = 'ratio' order by o.id, 2;"),
        ("cte", "with q as (select x.id, x.kind, {0} as v from {1} x) select q.id from q where q.v and q.kind = 'ratio' order by q.id;"),
        ("cte_outside", "with q as (select * from {1} where kind = 'ratio') select x.id from q x where {0} order by x.id;"),
        ("cte_indexed", "with q as (select * from {1} where kind = 'ratio') select x.id from q x where x.grp = 1 and ({0}) order by x.id;"),
        ("derived_indexed", "select x.id from (select id, grp, n, m, a, b, d, ok, kind from {1} where m <> 0) x where x.grp = 1 and ({0}) order by x.id;"),
        ("derived_checked", "select q.id from (select x.id, x.kind, x.grp from {1} x where {0}) q where q.grp = 1 and q.kind = 'ratio' order by q.id;"),
        ("derived_grouped", "select q.grp from (select x.grp, x.kind from {1} x where {0} group by x.grp, x.kind) q where q.kind = 'ratio' order by q.grp;"),
        ("derived_union", "select q.id from (select x.id, x.kind from {1} x where {0} union all select o.id, 'o' from o) q where q.kind = 'ratio' order by q.id;"),
        ("derived_value", "select q.id from (select x.id, x.grp, {0} as v from {1} x where x.kind = 'ratio') q where q.grp = 1 and q.v order by q.id;"),
        ("derived_value_join", "select q.id, o.id as o from (select x.id, x.grp, {0} as v from {1} x where x.kind = 'ratio') q join o on o.t_id = q.id where q.grp = 1 and q.v order by q.id, o.id;"),
        ("derived_order", "select q.id, q.v from (select x.id, x.kind, {0} as v from {1} x where x.grp = 1) q join o on o.t_id = q.id where o.w = 1 order by q.id;"),
        ("view_checked", "create view v as select x.id, x.kind from {1} x where {0}; select id from v where kind = 'ratio' order by id;"),
        ("view_nested", "create view v as select x.id, x.kind, x.grp from {1} x where {0}; create view w as select id, kind from v where grp = 1; select id from w where kind = 'ratio' order by id;"),
        ("view_outside", "create view v as select id, grp, kind, n, m, a, b, d, ok from {1} where kind = 'ratio'; select x.id from v x where x.grp = 1 and ({0}) order by x.id;"),
        ("view_filtered", "create view v as select x.id, x.kind, {0} as v from {1} x; select id from v where v and kind = 'ratio' order by id;"),
        ("update_where", "update {1} x set kind = 'new' where {0}; select id, kind from {1} order by id;"),
        ("update_from", "update {1} x set kind = 'new' from o where o.t_id = x.id and ({0}); select id, kind from {1} order by id;"),
        ("delete", "delete from {1} x where {0}; select id from {1} order by id;"),
        ("delete_using", "delete from {1} x using o where o.t_id = x.id and ({0}); select id from {1} order by id;"),
        ("insert_where", "insert into s (id, x) select x.id + 10, true from {1} x where {0} on conflict do nothing; select id from s order by id;"),
    ];

    /// <summary>Aggregates and window functions whose argument fails, with a filter that excludes the row.</summary>
    private static readonly string[] FilteredCalls =
        ["sum({0}){1}", "count({0}){1}", "max({0}){1}", "min({0}){1}", "round(avg({0}){1}, 2)", "sum(distinct {0}){1}"];

    private static readonly (string Key, string Value, string Check)[] FilteredValues =
    [
        ("quotient", "x.n / x.m", "x.m <> 0"),
        ("rounded", "round(x.a / x.b, 2)", "x.b <> 0"),
        ("small", "x.n::smallint", "x.n < 30000"),
        ("double", "x.n / x.d", "x.d <> 0"),
    ];

    private static readonly (string Key, string Suffix)[] Windows =
        [("group", ""), ("all", " over ()"), ("partition", " over (partition by x.grp)"), ("running", " over (order by x.id)"), ("frame", " over (order by x.id rows 1 preceding)")];

    /// <summary>The same rows in a plain table, and in a table whose indexes cover the guarded expressions.</summary>
    private static readonly string[] Tables = ["t", "c"];

    /// <summary>Returns each query with its place, and whether PostgreSQL may evaluate its conditions in another order than SQLite.</summary>
    internal static IEnumerable<(string Name, string Sql, bool IsReordered)> Build() =>
        BuildConditions(ValuePlaces, isReordered: false).Concat(BuildConditions(FilterPlaces, isReordered: true)).Concat(BuildFilteredCalls());

    private static IEnumerable<(string Name, string Sql, bool IsReordered)> BuildConditions((string Key, string Format)[] places, bool isReordered) =>
        from place in places
        from expression in Expressions
        from condition in Conditions
        from table in Tables
        let sql = Fill(condition.Format, expression.Guard, expression.Check)
        select ($"{place.Key}.{expression.Key}.{condition.Key}.{table}", Fill(place.Format, IsQualified(place.Key) ? sql : sql.Replace("x.", string.Empty, StringComparison.Ordinal), table), isReordered);

    /// <summary>The definition of a table or an index names its columns without a table.</summary>
    private static bool IsQualified(string place) =>
        place is not ("generated" or "check" or "index" or "partial_index");

    private static IEnumerable<(string Name, string Sql, bool IsReordered)> BuildFilteredCalls() =>
        from call in FilteredCalls
        from value in FilteredValues
        from window in Windows
        where (window.Suffix.Length == 0 || !call.Contains("distinct", StringComparison.Ordinal))
            && (value.Key != "double" || !(call.StartsWith("round", StringComparison.Ordinal) || call.StartsWith("sum(distinct", StringComparison.Ordinal)))
        from table in Tables
        let filtered = Fill(call, value.Value, $" filter (where {value.Check}){window.Suffix}")
        let sorted = window.Suffix.Length == 0 ? string.Empty : " order by x.id"
        select ($"filtered_{call}.{value.Key}.{window.Key}.{table}", $"select {filtered} as v from {table} x{sorted};", false);

    private static string Fill(string format, string first, string second) =>
        format.Replace("{0}", first, StringComparison.Ordinal).Replace("{1}", second, StringComparison.Ordinal);
}
