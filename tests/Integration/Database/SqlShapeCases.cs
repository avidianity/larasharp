using static Larasharp.Tests.Integration.Database.SqlResultOutcome;

namespace Larasharp.Tests.Integration.Database;

/// <summary>Statements over subqueries, common table expressions and views that SQLite computes in another way than PostgreSQL.</summary>
internal static class SqlShapeCases
{
    internal const string Schema = """
        create table t (id int primary key, g int, n int, m int);
        create table u (id int primary key, g int, n int, m int);
        create view rates as select g, sum(n) * 100 / sum(m) as rate, count(*)::int as c from t group by g;
        create view pairs as select t.id, t.n as v from t join u on u.g = t.g union all select t.id, u.m from t full join u on u.id = t.id;
        create table l (id int primary key, g int, n int, m int);
        create table o (id int primary key, g int, w int);
        create view v as select g, count(*)::int as c, sum(n)::int / sum(m)::int as r from l group by g;
        create view rk as select g, sum(n) as total, rank() over (order by sum(n)::int / sum(m)::int desc) as pos from l group by g;
        create view inner_unread as select q.g, q.c from (select g, count(*)::int as c, sum(n)::int / sum(m)::int as r from l group by g) q;
        create view keys as select id, gen_random_uuid() as u from o;
        insert into l values (1, 1, 4, 0), (2, 1, 2, 0), (3, 2, 6, 3), (4, null, 3, 3), (5, 2, 6, 3), (6, 3, 8, 0), (7, 3, null, null);
        insert into o values (1, 1, 2), (2, 2, 0), (3, 3, 1), (4, null, 4), (5, 9, 5);
        insert into t values (1, 1, 4, 0), (2, 1, 2, 5), (3, 2, 6, 0), (4, null, 3, 3), (5, 2, 1, 0), (6, 3, 8, 2), (7, 3, null, 4);
        insert into u values (1, 1, 4, 1), (2, 3, 2, 0), (4, null, 2, 0), (9, 2, 0, 0);
        """;

    private const string Rates = "select g, sum(n) * 100 / sum(m) as rate, count(*)::int as c from t group by g";
    private const string Ratios = "select g, count(*)::int as c, sum(n)::int / sum(m)::int as r from l group by g";
    private const string Pairs = "select t.id, t.n as v from t join u on u.g = t.g union all select t.id, u.m from t full join u on u.id = t.id";

    internal static readonly SqlResultCase[] UnreadColumns =
    [
        new(Same, "select g, c from rates order by g;"),
        new(Same, "select count(*) as k from rates;"),
        new(Same, "select u.id, r.c from u join rates r on r.g = u.g order by u.id;"),
        new(Same, "select r.c from rates r where r.g = 3;"),
        new(Same, "create view named as select g, c, rate from rates; select g, c from named order by g;"),
        new(Same, $"with r as ({Rates}) select g, c from r order by g;"),
        new(Same, $"select g, c from ({Rates}) r order by g;"),
        new(Same, "select id, k from (select id, row_number() over (order by id) as k, n / m as x from t) r order by id;"),
        new(Same, "select g, rate from rates where g = 3;"),
        new(BothFail, "select g, rate from rates order by g;"),
        new(BothFail, "select * from rates order by g;"),
        new(BothFail, "select g from rates order by rate, g;"),
        new(BothFail, "select g from rates where rate > 1 order by g;"),
        new(BothFail, "select max(rate) as x from rates;"),
        new(BothFail, $"with r as materialized ({Rates}) select g, c from r order by g;"),
        new(BothFail, $"with r as ({Rates}) select a.g, b.c from r a join r b on a.g = b.g order by a.g;"),
        new(BothFail, $"select g, c from (select distinct * from ({Rates}) q) r order by g;"),
        new(BothFail, "update o set w = v.c from v where v.g = o.g returning o.id, o.w;"),
        new(BothFail, "delete from o where g in (select g from v) returning id;"),
        new(BothFail, "delete from o using v where v.g = o.g;"),
        new(BothFail, "delete from o where exists (select 1 from v where v.g = o.g) returning id;"),
        new(BothFail, "delete from o where not exists (select 1 from v where v.g = o.g) returning id;"),
        new(BothFail, "delete from o where g in (select g from inner_unread) returning id;"),
        new(BothFail, $"delete from o where g in (select g from ({Ratios}) q) returning id;"),
        new(BothFail, $"with q as ({Ratios}) update o set w = q.c from q where q.g = o.g returning o.id;"),
        new(BothFail, $"with q as ({Ratios}) delete from o where g in (select g from q) returning id;"),
        new(BothFail, "select g, total from rk order by 1;"),
        new(BothFail, "select count(*) from rk;"),
        new(BothFail, "select g, c from (with q as (select * from l) select g, count(*)::int as c, sum(n)::int / sum(m)::int as r from q group by g union all select g, count(*)::int, 1 from q group by g) z order by 1, 2;"),
        new(BothFail, "with q as (select g, sum(n)::int / sum(m)::int as r, gen_random_uuid() as u from l group by g) select g from q order by 1;"),
        new(BothFail, "with q as (select l.g, sum(n)::int / sum(m)::int as r from l join keys on keys.id = l.id group by l.g) select g from q order by 1;"),
        new(BothFail, "with q as (select gen_random_uuid() as u, g, sum(n)::int / sum(m)::int as r from l group by g) select g, r from q where g = 2;"),
        new(BothFail, "select id from o where exists (select max(v.r) from v where v.g = o.g) order by id;"),
        new(BothFail, "select g from (select id as g, w as r from o union select 9, 9 union all select g, sum(n)::int / sum(m)::int from l group by g) q order by g;"),
        new(BothFail, "select g from (select g, r from v union all (select 7, 8 union select 9, 9)) q order by g;"),
        new(BothFail, "select g from (select 1 as g, 1 as r, 1::bigint as k union all select 2, 2, 2 union all select g, sum(n)::int / sum(m)::int, count(*) from l group by g) q order by g;"),
        new(BothFail, "with q as (select g, sum(n)::int / sum(m)::int as r from l where exists (select gen_random_uuid(), n / m from l) group by g) select g from q order by g;"),
        new(BothFail, "select g from (select g, sum(n)::int / sum(m)::int as r from l group by g window w as (order by sum(n)::int / sum(m)::int)) q order by g;"),
        new(Same, "select g, c from inner_unread order by g;"),
        new(Same, "select id from o where exists (select * from v where v.g = o.g) order by id;"),
        new(Same, "select id from o where exists (select v.* from v where v.g = o.g) order by id;"),
        new(Same, "select id from o where exists (select v.r from v where v.g = o.g) order by id;"),
        new(Same, "select id from o where g in (select g from v) order by id;"),
        new(SqliteRaises, $"with rep as ({Ratios} union all select 0, count(*)::int, null from l) select g, c from rep order by 1, 2;"),
        new(Same, "with rep as (select g, count(*)::int as c, sum(n)::int / nullif(sum(m), 0)::int as r from l group by g union all select 0, count(*)::int, null from l) select g, c from rep order by 1, 2;"),
        new(Same, $"with q as not materialized ({Ratios}) select a.g, b.c from q a join q b on a.g = b.g order by a.g;"),
        new(SqliteRaises, "insert into o select g + 100, c, 1 from v where g is not null returning id;"),
        new(SqliteRaises, "update o set w = (select v.c from v where v.g = o.g) returning id;"),
        new(SqliteRaises, "select id from o where exists (select v.r from v where v.g = o.g limit 1) order by id;"),
        new(SqliteRaises, "select g from (select distinct on (g) g, id, n / m as r from l order by g, id) z order by g;"),
        new(SqliteRaises, "select o.id from o left join v on v.g = o.g and v.r > 0 order by 1;"),
        new(SqliteRaises, "with t as (select 1 as x) select r.g, r.c, t.x from rates r, t order by r.g;"),
    ];

    internal static readonly SqlResultCase[] Unions =
    [
        new(Same, $"select * from ({Pairs}) z where v is not null order by 1, 2;"),
        new(Same, $"with z as ({Pairs}) select * from z where v is not null order by 1, 2;"),
        new(Same, $"with recursive z as ({Pairs}) select * from z where v is not null order by 1, 2;"),
        new(Same, "select id, v from pairs where v is not null order by 1, 2;"),
        new(Same, $"select * from ({Pairs} union all select id, n from u) z where v is not null order by 1, 2;"),
        new(Same, $"select * from (select id, n as v from u union all ({Pairs})) z where v is not null order by 1, 2;"),
        new(Same, "select * from (select id, n as v from t union all select t.id, u.m from t right join u on u.id = t.id) z where v is null or id > 3 order by 1, 2;"),
        new(Same, "select * from (select id, n as v from t where id in (select id from u) union all select t.id, u.m from t full join u on u.id = t.id) z order by 1, 2;"),
        new(Same, "with recursive z as (select t.id, u.m as v from t full join u on u.id = t.id union all select id + 10, v from z where id < 5) select id, v from z where v is not null order by 1, 2;"),
        new(Same, $"select t.id, z.v from t left join ({Pairs}) z on z.id = t.id and z.v > 1 order by 1, 2;"),
    ];
}
