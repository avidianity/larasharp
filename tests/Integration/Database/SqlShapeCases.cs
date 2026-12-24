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
        insert into t values (1, 1, 4, 0), (2, 1, 2, 5), (3, 2, 6, 0), (4, null, 3, 3), (5, 2, 1, 0), (6, 3, 8, 2), (7, 3, null, 4);
        insert into u values (1, 1, 4, 1), (2, 3, 2, 0), (4, null, 2, 0), (9, 2, 0, 0);
        """;

    private const string Pairs = "select t.id, t.n as v from t join u on u.g = t.g union all select t.id, u.m from t full join u on u.id = t.id";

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
