using static Larasharp.Tests.Integration.Database.SqlResultOutcome;

namespace Larasharp.Tests.Integration.Database;

/// <summary>Statements with an expression that fails for some rows, written by hand to complete <see cref="SqlGuardQueries"/>.</summary>
internal static class SqlGuardCases
{
    internal const string Schema = """
        create table e (id int primary key, n int, m int, a numeric(8, 2), b numeric(8, 2), ok boolean);
        create table t (id int primary key, grp int, kind text, n int, m int);
        create index t_grp on t (grp, n, m);
        create view ratios as select id, m <> 0 and n / m > 1 as is_high from e;
        create view high as select id from e where m <> 0 and n / m > 1;
        create table z (n int, m int);
        insert into e values (1, 5, 0, 5, 0, null), (2, 6, 2, 6, 2, null), (3, null, 0, null, 0, true), (4, 40000, 1, 1, 1, false);
        insert into t values (1, 1, 'plain', 5, 0), (2, 1, 'ratio', 6, 2), (3, 2, 'ratio', 5, 0);
        """;

    private static readonly string NineQuotients = string.Concat(Enumerable.Repeat(" / nullif(m, 0)", 4)) + string.Concat(Enumerable.Repeat(" / m", 5));

    internal static readonly SqlResultCase[] Values =
    [
        new(Same, "select id, m <> 0 and n / m > 1 as x from e order by id;"),
        new(Same, "select id, m = 0 or n / m > 1 as x from e order by id;"),
        new(Same, "select id, coalesce(m <> 0 and n / m > 1, false) as x, (m <> 0 and n / m > 1) is true as y, (m <> 0 and n / m > 1)::int as z from e order by id;"),
        new(Same, "select id from e order by (m <> 0 and n / m > 1), id;"),
        new(Same, "select bool_or(m <> 0 and n / m > 1) as x, bool_and(m = 0 or n / m > 1) as y from e;"),
        new(Same, "select id, n < 30000 and n::smallint > 0 as x from e order by id;"),
        new(Same, "select id, is_high from ratios order by id;"),
        new(Same, "update e set ok = m <> 0 and n / m > 1; select id, ok from e order by id;"),
        new(Same, "insert into e as x (id) values (1), (2) on conflict (id) do update set ok = x.m <> 0 and x.n / x.m > 1; select id, ok from e order by id;"),
        new(Same, "create index e_high on e ((m <> 0 and n / m > 1)); select count(*) as k from e;"),
        new(Same, "create table g (n int, m int, q boolean generated always as (m <> 0 and n / m > 1) stored); insert into g values (5, 0), (6, 2); select q from g order by n;"),
        new(BothFail, "select id, n / m > 1 and m <> 0 as x from e order by id;"),
        new(BothFail, "select id, n::smallint > 0 and n < 30000 as x from e order by id;"),
        new(BothFail, "create index e_high on e ((n / m > 1)); select count(*) as k from e;"),
    ];

    internal static readonly SqlResultCase[] Filters =
    [
        new(Same, "select id from e where n / m > 0 and m <> 0 order by id;"),
        new(Same, "select id from t where grp = 1 and kind = 'ratio' and n / m > 1;"),
        new(Same, "select t.id from t join e on e.id = t.id and t.n / t.m > 1 where t.kind = 'ratio' and t.grp = 1;"),
        new(Same, "select q.id from (select id, grp, n, m from t where kind = 'ratio') q where q.grp = 1 and q.n / q.m > 1;"),
        new(Same, "with q as (select id, grp, n, m from t where kind = 'ratio') select id from q where grp = 1 and n / m > 1;"),
        new(Same, "select e.id, t.id as t from e left join t on t.id = e.id and t.kind = 'ratio' and t.grp = 1 and t.n / t.m > 1 order by e.id;"),
        new(Same, "select id from high order by id;"),
        new(Same, "with recursive r as (select 1 as k union all select k + 1 from r where k < 3) select id from e join r on r.k = e.id where e.m <> 0 and e.n / e.m > 1;"),
        new(Same, "select grp, sum(n / m) as s from t where m <> 0 group by grp having grp = 1 and sum(n) / grp > 1;"),
        new(BothFail, "select id from e where n / m > 0;"),
        new(Refused, "with e as (select 1 as id) select high.id from high, e;"),
    ];

    internal static readonly SqlResultCase[] Windows =
    [
        new(Same, "select id, sum(n / m) filter (where m <> 0) over () as s from e order by id;"),
        new(Same, "select id, count(distinct n / nullif(m, 0)) as k from e group by id order by id;"),
        new(Same, "select id, lag(n / nullif(m, 0)) over (order by id) as x from e order by id;"),
        new(Same, "select id, lag(n / m) over (order by id) as x from e where m <> 0 order by id;"),
        new(Same, "select id, lag(n / m) over (order by id) as x from (select 1 as id, 6 as n, 3 as m union all select 2, 8, 4 union all select 3, 5, 0) q order by id;"),
        new(BothFail, "select id, lag(n / m) over (order by id desc) as x from (select 1 as id, 6 as n, 3 as m union all select 2, 8, 4 union all select 3, 5, 0) q order by id;"),
        new(Same, "select id, lead(n / m, 1, -1) over (order by id) as x from e where m <> 0 order by id;"),
        new(Same, "select id, last_value(n / m) over (order by id) as x from e where m <> 0 order by id;"),
        new(Same, "select id, nth_value(n / m, 2) over (order by id) as x from e where m <> 0 order by id;"),
        new(BothFail, "select id, first_value(n / m) over (order by id) as x from e order by id;"),
        new(Refused, "select id, lag(q) over (order by id) as x from (select id, n / m as q from e) s order by id;"),
        new(Same, "select m, case when m > 0 then sum(n / m) end as x from e where m > 0 group by m order by m;"),
        new(BothFail, "select m, case when m > 0 then sum(n / m) end as x from e group by m order by m;"),
        new(Refused, "select id, sum(n / m) over (order by id rows between 2 preceding and 1 preceding) as x from e order by id;"),
        new(BothFail, "select id, sum(n / m) over () as s from e order by id;"),
    ];

    internal static readonly SqlResultCase[] Constants =
    [
        new(Refused, "select id, case when id > 100 then 1 / 0 else 0 end as x from e order by id;"),
        new(Refused, "select n / 0 as x from e where id > 100;"),
        new(Refused, "select n % (1 - 1) as x from e where id > 100;"),
        new(Refused, "select mod(n, 0) as x from e where id > 100;"),
        new(Refused, "select round(a / 0.00, 2) as x from e where id > 100;"),
        new(Refused, "select case when id > 100 then 40000::smallint end as x from e;"),
        new(Refused, "select n / length('ab') as x from e order by id;"),
        new(Same, "select n / 2 as x, n % 7 as y, n / (3 - 1) as z, n / null::int as v from e order by id;"),
        new(Same, "select null::int / 0 as x from e order by id;"),
        new(Refused, "create table v (n int, m int, q int generated always as (n / m) virtual); insert into v values (5, 0); select n from v;"),
        new(Same, "create table v (n int, m int, q int generated always as (n / nullif(m, 0)) virtual); insert into v values (5, 0), (6, 2); select n, q from v order by n;"),
    ];

    internal static readonly SqlResultCase[] Parameters =
    [
        new(Same, "select id from e order by id limit @p;", Parameters: [("p", 2)]),
        new(Same, "select id from e order by id limit @p;", Parameters: [("p", 2L)]),
        new(Same, "select id from e order by id limit @p;", Parameters: [("p", null)]),
        new(Same, "select id from e order by id limit @p offset @p;", Parameters: [("p", 1)]),
        new(BothFail, "select id from e order by id limit @p;", Parameters: [("p", -1)]),
        new(BothFail, "select id from e order by id offset @p;", Parameters: [("p", -1L)]),
        new(SqliteRaises, "select id from e order by id limit @p;", Parameters: [("p", 2.5m)]),
        new(SqliteRaises, "select id from e order by id offset @p;", Parameters: [("p", 1.5d)]),
        new(Same, "select id from e order by id limit @s offset (@p - 1) * @s;", Parameters: [("p", 2), ("s", 1)]),
        new(Same, "select id from e order by id limit @s offset (@p - 1) * @s;", Parameters: [("p", 2L), ("s", 3)]),
        new(Same, "select id from e order by id limit @s offset (@p - 1) * @s;", Parameters: [("p", null), ("s", 1)]),
        new(Same, "select id from e order by id offset ((@p - 1) * @s)::int;", Parameters: [("p", 2), ("s", 2)]),
        new(Same, "select id from e order by id limit (@p + 1)::bigint;", Parameters: [("p", 1L)]),
        new(Same, "select id from e order by id offset ((@p - 1) * @s)::smallint;", Parameters: [("p", null), ("s", 2)]),
        new(BothFail, "select id from e order by id offset (@p - 1) * @s;", Parameters: [("p", 0), ("s", 2)]),
        new(BothFail, "select id from e order by id limit ((@p - 1) * @s)::int;", Parameters: [("p", 0), ("s", 2)]),
        new(BothFail, "select id from e order by id offset ((@p - 1) * @s)::int;", Parameters: [("p", 2000000000L), ("s", 100L)]),
        new(SqliteRaises, "select id from e order by id offset (@p - 1) * @s;", Parameters: [("p", 2.5m), ("s", 1)]),
        new(SqliteRaises, "select id from e order by id offset ((@p - 1) * @s)::int;", Parameters: [("p", 2.5d), ("s", 1)]),
        new(Same, "select id from e order by id limit @p::numeric;", Parameters: [("p", 2m)]),
        new(Same, "select id from e order by id limit @p::numeric;", Parameters: [("p", 2.5m)]),
        new(Same, "select id from e order by id limit @p::numeric;", Parameters: [("p", 2.4m)]),
        new(Same, "select id from e order by id limit @p::numeric;", Parameters: [("p", null)]),
        new(Same, "select id from e order by id limit @p::float8;", Parameters: [("p", 2d)]),
        new(Same, "select id from e order by id limit @p::float8;", Parameters: [("p", 2.5d)]),
        new(Same, "select id from e order by id limit @p::float8;", Parameters: [("p", 3.5d)]),
        new(Same, "select id from e order by id limit @p::float8;", Parameters: [("p", -0.4d)]),
        new(Same, "select id from e order by id offset @p::numeric;", Parameters: [("p", 1.5m)]),
        new(Same, "select id from e order by id limit @p::numeric(5, 1);", Parameters: [("p", 2.5m)]),
        new(Same, "select id from e order by id limit @p::int offset @p::bigint;", Parameters: [("p", 2)]),
        new(Same, "select id from e order by id limit @p::int;", Parameters: [("p", null)]),
        new(BothFail, "select id from e order by id limit @p::int;", Parameters: [("p", -2)]),
        new(BothFail, "select id from e order by id limit @p::numeric;", Parameters: [("p", -1m)]),
        new(BothFail, "select id from e order by id offset @p::float8;", Parameters: [("p", -0.6d)]),
        new(Same, "select n / @p as x from e order by id;", Parameters: [("p", 2)]),
        new(BothFail, "select n / @p as x from e order by id;", Parameters: [("p", 0)]),
        new(SqliteRaises, "select @p::timestamp as x;", Parameters: [("p", "2026-01-01T24:00:00.0000000")]),
        new(SqliteRaises, "select @p::timestamptz as x;", Parameters: [("p", "2026-01-01T24:00:00.0000000Z")]),
        new(Same, "select @p::timestamp as x;", Parameters: [("p", "2026-01-01T23:59:59.0000000")]),
    ];

    internal static readonly SqlResultCase[] Chains =
    [
        new(Same, $"select n{NineQuotients} as x from e where m <> 0 order by id;"),
        new(BothFail, $"select n{string.Concat(Enumerable.Repeat(" / m", 9))} as x from e order by id;"),
        new(Same, "select round(round(round(a / b, 2) / b, 2) / b, 2) as x from e where b <> 0 order by id;"),
    ];

    internal static readonly SqlResultCase[] Combined =
    [
        new(Same, "select id from e where id = 1 or (m <> 0 and n / m > 1) order by id;"),
        new(Same, "select e.id from e join t using (id) where t.kind = 'ratio' and e.m <> 0 and e.n / e.m > 1 order by e.id;"),
        new(Same, "select id from t where grp = 1 and kind = 'ratio' and n / m > 1 order by id limit 1;"),
        new(Same, "select id from t where (grp, kind) = (1, 'ratio') and n / m > 1;"),
        new(Same, "select id from t where kind = 'ratio' and grp = 1 and 6 / m between 1 and 4;"),
        new(Same, "select count(*) as k from t where grp = 1 and kind = 'ratio' and n / m > 1;"),
        new(Same, "select kind, max(n / m) as x from t where m <> 0 group by kind order by kind collate \"C\";"),
        new(Same, "select id, (select max(x.n / x.m) from t x where x.id = e.id and x.m <> 0) as v from e order by id;"),
        new(Same, "select id from e where exists (select 1 from t where t.id = e.id and t.grp = 1 and t.kind = 'ratio' and t.n / t.m > 1);"),
        new(Same, "select id from e where id in (select t.id from t where t.grp = 1 and t.kind = 'ratio' and t.n / t.m > 1);"),
        new(Same, "select id from (select id, n / m as r from e where m <> 0) q where r > 1 order by id;"),
        new(Same, "select q.r from (select id, n / m as r from t where kind = 'ratio') q where q.id = 2;"),
        new(Same, "with q as materialized (select id, grp, n, m from t where kind = 'ratio') select id from q where grp = 1 and n / m > 1;"),
        new(Same, "select a.id from t a join t b on a.grp = b.grp and a.kind = 'ratio' and b.kind = 'ratio' and a.n / b.m > 1 where a.grp = 1 order by a.id;"),
        new(Same, "select e.id, x.id as x from e left join (select id, grp, n / m as r from t where kind = 'ratio') x on x.id = e.id and x.grp = 1 where e.id < 3 order by e.id;"),
        new(Same, "select id from high h where h.id = 2;"),
        new(Same, "select h.id, t.id as t from t left join high h on h.id = t.id order by t.id;"),
        new(Same, "select id from e where m <> 0 and n / m > 1 union select id from t where grp = 1 and kind = 'ratio' and n / m > 1 order by id;"),
        new(Same, "select id from e where m <> 0 and n / m > 1 except select id from high order by id;"),
        new(Same, "delete from t where grp = 1 and kind = 'ratio' and n / m > 1; select id from t order by id;"),
        new(Same, "update t set n = n / m where grp = 1 and kind = 'ratio'; select id, n from t order by id;"),
        new(Same, "update t set n = e.n / e.m from e where e.id = t.id and e.m <> 0; select id, n from t order by id;"),
        new(Same, "insert into z (n, m) select n / m, m from t where grp = 1 and kind = 'ratio'; select n, m from z;"),
        new(Same, "insert into e as x (id, n) values (1, 1), (2, 1) on conflict (id) do update set n = x.n / x.m where x.m <> 0; select id, n from e order by id;"),
        new(Same, "select id, n / m as r from e where m <> 0 order by n / m, id;"),
        new(Same, "select distinct n / m as r from e where m <> 0 order by r;"),
        new(Same, "select id from t where grp = 1 and kind = 'ratio' and not (n / m > 5) and n::smallint > 0;"),
        new(Same, "select sum(case when m <> 0 then n / m end) as x from e;"),
        new(Same, "select id from e where case when m = 0 then false else n / m > 1 end order by id;"),
        new(Same, "select id from e where coalesce(nullif(m, 0), 1) > 0 and n / nullif(m, 0) > 1 order by id;"),
        new(Same, "select id, row_number() over (partition by grp order by n / nullif(m, 0), id) as r from t order by id;"),
        new(Same, "select id from (select id, grp, n, m, row_number() over (order by id) as r from t where kind = 'ratio') q where q.r = 1 and q.n / q.m > 1;"),
        new(Same, "select grp from t where kind = 'ratio' and grp = 1 group by grp having min(n) / min(m) > 1;"),
        new(Same, "select t.id from t, e where t.id = e.id and t.grp = 1 and t.kind = 'ratio' and t.n / t.m > 1 and e.a > 0;"),
        new(Same, "select id from t where grp = @p and kind = 'ratio' and n / m > 1;", Parameters: [("p", 1)]),
    ];
}
