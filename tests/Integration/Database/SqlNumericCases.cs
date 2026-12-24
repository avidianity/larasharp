using System.Globalization;

namespace Larasharp.Tests.Integration.Database;

/// <summary>Random rows and the expressions on exact <c>numeric(p, s)</c> columns that both databases must compute with equal decimals.</summary>
internal static class SqlNumericCases
{
    internal const int RowCount = 400;

    internal const string Schema = """
        create table n (
            id int primary key,
            a numeric(12, 2) not null default 0.005,
            b decimal(10, 4),
            c numeric(5, 3),
            z numeric(15) not null,
            q int not null,
            big bigint not null,
            price double precision not null,
            total numeric(12, 2) generated always as (a * c) stored,
            half numeric(10, 1) generated always as (b) stored,
            check (a > -10000000000.5)
        );
        """;

    /// <summary>Expressions that are selected for every row.</summary>
    internal static readonly string[] RowExpressions =
    [
        "a", "b", "c", "z", "total", "half", "a + b", "a - b", "b - a", "a * c", "a * q", "q * a", "a + q", "q - c", "a + big", "z + 1", "z - a",
        "a + 0.005", "a * 1.1", "a * 0.075", "a * -1.5", "-a", "+a", "abs(b)", "-(a * c)",
        "case when q > 0 then 0.9 else 1 end * a", "q * 1.075", "q * 0.5 - 1", "coalesce(b, 1.5 * 2)",
        "a * (1 + c)", "a * 100 - q", "round(a)", "round(b)", "round(b, 0)", "round(b, 1)", "round(b, 2)", "round(b, 3)", "round(b, 4)", "round(b, 9)",
        "round(c, 2)", "round(a * c, 2)", "round(-b, 2)", "round(a * 0.075, 2)", "round(round(b, 3), 2)",
        "round(a / 3, 2)", "round(a / 3.0, 4)", "round(q / 7.0, 3)", "round(a / nullif(b, 0), 2)", "round(b / nullif(a, 0), 6)", "round(a * 100 / nullif(z, 0), 2)",
        "round(a / 8, 2)", "round(a / 200, 2)", "round(c / 0.02, 0)", "(a / 7)::numeric(15, 3)", "round(a / nullif(q, 0), 1)",
        "b::numeric(10, 2)", "b::numeric(12, 0)", "b::numeric(15, 6)", "(a * c)::numeric(15, 1)", "1.005::numeric(5, 2)", "-0.005::numeric(5, 2)", "(-0.005)::numeric(5, 2)",
        "'1.005'::numeric(5, 2)", "q::numeric(12, 2)", "a::numeric", "null::numeric(5, 2)",
        "b::int", "b::bigint", "c::smallint", "(b * 10)::int", "round(c, 1)::bigint", "a::double precision", "a * price", "price - a", "a / price", "b + price",
        "floor(b)", "ceil(b)", "ceiling(c)", "sign(b)", "floor(-a)", "floor(a) + 0.5",
        "coalesce(b, 0)", "coalesce(b, a)", "coalesce(b, q)", "coalesce(b, 0.12345)", "coalesce(b, '1.5')", "nullif(b, 0)", "nullif(a, b)", "greatest(a, b, c)", "least(a, b, 0)", "greatest(b, q)",
        "case when b > 0 then b when b = 0 then 1 else a end", "case when a > b then a end", "case round(c) when 1 then a when 1.5 then b else c end",
        "a > b", "a = round(b, 2)", "b = a", "a >= q", "q < b", "big > a", "a > price", "a <> 0.01", "b < -0.0001", "a between -1.5 and b", "b not between c and a",
        "a in (0, 0.01, 1.00, 2.5)", "b in (0.0050, 1)", "b is distinct from a", "b is null", "(a, b) = (b, a)", "a = '0.01'", "a > 1.00000000001",
        "a in (select b from n)", "0.01 in (select a from n)", "(select max(b) from n) - a",
        "sum(a) over (order by id)", "sum(b) over (partition by q % 3 order by id)", "sum(c) filter (where a > 0) over ()", "round(avg(b) over (partition by q % 4), 2)",
        "lag(a) over (order by id)", "lag(b, 1, 0) over (order by id)", "first_value(b) over (order by id)", "max(b) over (partition by q % 3)", "rank() over (order by a)",
        "dense_rank() over (partition by q % 3 order by b nulls last, id)",
    ];

    /// <summary>Expressions with many digits, which are selected for the rows where the result has at most 15.</summary>
    internal static readonly string[] SmallRowExpressions =
    [
        "(a + b) * c", "(a - b) * (c + 1)", "a * c - b * c + a", "round(a * b * 0.5, 2)", "round(a * b / 3, 2)", "a * a * a",
    ];

    /// <summary>Complete queries on the random rows.</summary>
    internal static readonly string[] Queries =
    [
        "select sum(a), sum(b), sum(c), sum(a * c), sum(z), sum(a * q), sum(-b), sum(a) + 1 from n",
        "select sum(a) * 0.5, sum(a) - sum(b), round(sum(a) / 7, 2), round(sum(a) / count(*), 3), coalesce(sum(a) filter (where id < 0), 0) from n",
        "select sum(distinct c), count(distinct c), round(avg(distinct c), 4), min(a), max(a), min(b), max(b) from n",
        "select round(avg(a)), round(avg(a), 1), round(avg(a), 2), round(avg(a), 5), round(avg(b), 4), round(avg(b), 2), round(avg(c), 3), avg(a)::numeric(12, 2), round(avg(a * c), 2) from n",
        "select round(avg(q), 2), round(avg(q), 0), avg(q)::numeric(12, 3), round(avg(a) filter (where id < 0), 2), sum(a) filter (where id < 0) from n",
        "select q % 5, sum(a), round(avg(a), 2), round(avg(c), 1), count(*) from n group by q % 5 having sum(a) > -100000000 order by 1",
        "select id from n order by a, id", "select id from n order by b desc nulls last, id", "select id from n order by a * c, id", "select id, a from n order by abs(a) desc, id limit 20",
        "select c, count(*) from n group by c order by c nulls first", "select distinct round(b, 0) as r from n order by r nulls last",
        "select round(b, 1) as r, sum(a) from n group by round(b, 1) order by r nulls last",
        "select a from n union select b from n where b is not null order by 1", "select a from n where id < 30 union all select 0 union all select 1.5 order by 1",
        "select c from n intersect select round(b, 3) from n order by 1", "select x.a, y.b from n x join n y on x.a = round(y.b, 2) order by x.id, y.id",
        "with t as (select id, a * c as v from n) select sum(v), max(v), min(v) from t", "select v.id, v.r from (select id, round(a, 1) as r from n) v where v.r > 0 order by v.id",
        "select column1 from (values (1.5), (2), (3.25)) v where column1 in (select 2.00 + c - c from n where c is not null) order by 1",
        "with recursive r as (select 1 as i, 0.50::numeric(12, 2) as v union all select i + 1, (v * 1.1)::numeric(12, 2) from r where i < 40) select i, v from r order by i",
    ];

    /// <summary>Statements that change rows, followed by a read of every column.</summary>
    internal static readonly string[] Writes =
    [
        "update n set a = b where b is not null", "update n set a = a * 1.075", "update n set a = b * c where b * c is not null",
        "update n set b = a * 0.005 where abs(a) < 10000000", "update n set q = b where b is not null", "update n set c = 0.0005", "update n set c = -1.0005, a = 2", "update n set a = round(a / 3, 2)",
        "insert into n (id, z, q, big, price) values (9001, 1, 1, 1, 1)", "insert into n (id, a, b, c, z, q, big, price) values (9001, 0.005, -0.00005, 1.0005, 0.5, 1, 1, 1)",
        "insert into n (id, a, b, c, z, q, big, price) values (9001, '0.015', '7', null, -0.5, 1, 1, 1), (9002, default, 1.23455, 9.9994, 2.5, 1, 1, 1)",
        "insert into n (id, a, b, c, z, q, big, price) select id + 10000, b, a * 1, c, b, b, b, b from n where false",
        "insert into n (id, a, b, c, z, q, big, price) select id + 10000, coalesce(b, 0), c, c, coalesce(b, 0), coalesce(b, 0), coalesce(b, 0), a from n",
        "insert into n (id, a, z, q, big, price) values (1, 1.005, 1, 1, 1, 1) on conflict (id) do update set a = n.a + excluded.a, b = excluded.a * n.c, z = excluded.a",
        "insert into n (id, a, z, q, big, price) values (1, 1.005, 1, 1, 1, 1) on conflict (id) do update set a = excluded.a where n.a <> excluded.a",
    ];

    /// <summary>Constructs without an exact translation.</summary>
    internal static readonly string[] Refused =
    [
        "select a / b from n", "select a / 3 from n", "select a % 2 from n", "select avg(a) from n", "select avg(a) + 1 from n", "select a::text from n", "select a || 'x' from n",
        "select concat(a, 'x') from n", "select round(a, q) from n", "select round(a, -1) from n", "select round(price::numeric, 2) from n", "select price::numeric(12, 2) from n",
        "select b * b * b * b from n", "select a * @p from n", "select a > (select avg(q) from n) from n", "select a + avg(q) over () from n", "update n set a = price", "select a::numeric(20, 2) from n",
        "select a = any(@p) from n", "select id from n where a = any(@p)", "select jsonb_build_object('a', a) from n", "select a > 0.1234567890123456 from n", "select a + 1e-3 from n",
        "select sum(a) / count(*) from n", "select trunc(a) from n", "select to_char(a, 'FM999.00') from n", "select stddev(a) from n", "select a::boolean from n", "update n set a = 'NaN'", "update n set a = 10000000000",
    ];

    internal static (string Name, object? Value)[] CreateRow(int id, SqlCaseRandom random) =>
    [
        ("id", id),
        ("a", NextDecimal(random, 2, id % 10 == 0 ? 9 : 4)),
        ("b", id % 9 == 0 ? null : NextDecimal(random, 4, 6)),
        ("c", id % 11 == 0 ? null : NextDecimal(random, 3, 2)),
        ("z", decimal.Truncate(NextDecimal(random, 0, 9))),
        ("q", random.Next(-50, 50)),
        ("big", (long)random.Next(-1000000, 1000000)),
        ("price", random.Next(1, 4000) / 8.0),
    ];

    /// <summary>Returns a value with the given number of decimals, and often one near zero or with a five as the last digit.</summary>
    internal static decimal NextDecimal(SqlCaseRandom random, int scale, int integerDigits)
    {
        var digits = random.Next(1, integerDigits + scale + 1);
        var units = random.NextInt64((long)Math.Pow(10, digits));
        if (random.Next(3) == 0)
            units = (units / 10 * 10) + 5;
        return new decimal(units) / (decimal)Math.Pow(10, scale) * (random.Next(2) == 0 ? 1 : -1);
    }

    internal static string Describe((string Name, object? Value)[] row) =>
        string.Join(", ", row.Select(static p => string.Create(CultureInfo.InvariantCulture, $"{p.Name}={p.Value ?? "null"}")));
}
