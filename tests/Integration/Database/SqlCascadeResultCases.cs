namespace Larasharp.Tests.Integration.Database;

/// <summary>Writes next to a table rebuild, where SQLite runs the file without foreign keys and so without cascades.</summary>
internal static class SqlCascadeResultCases
{
    private const string Family = """
        create table a (id int primary key, n int);
        create table c (id int primary key, a_id int references a on delete cascade on update cascade);
        create table s (id int primary key, up int references s on delete set null);
        insert into a values (1, 1), (2, 2);
        insert into c values (1, 1), (2, 2);
        insert into s values (1, null), (2, 1);

        """;

    private const string Rebuild = "alter table a alter column n type bigint; ";

    internal static SqlResultCase[] All() =>
    [
        .. new[]
        {
            Rebuild + "delete from a where id = 1; insert into a (id, n) values (1, 9);",
            "delete from a where id = 1; " + Rebuild,
            "update a set id = 5 where id = 1; " + Rebuild,
            "insert into a (id, n) values (1, 9) on conflict (id) do update set id = 5; " + Rebuild,
            "with gone as (delete from a where id = 1 returning id) select id from gone; " + Rebuild,
            "delete from s where id = 1; " + Rebuild,
        }.Select(static sql => Case(SqlResultOutcome.Refused, sql)),
        .. new[]
        {
            "delete from a where id = 1;",
            "update a set id = 5 where id = 1;",
            "update a set n = 5 where id = 1; " + Rebuild,
            "insert into a (id, n) values (1, 9) on conflict (id) do update set n = excluded.n; " + Rebuild,
            "delete from c where a_id = 1; " + Rebuild,
            "alter table c drop constraint c_a_id_fkey; delete from a where id = 1;",
        }.Select(static sql => Case(SqlResultOutcome.Same, sql)),
    ];

    private static SqlResultCase Case(SqlResultOutcome outcome, string sql) => new(
        outcome, Family + sql, Then: "select 1, id, n from a union all select 2, id, a_id from c union all select 3, id, up from s order by 1, 2;", IsMigration: true);
}
