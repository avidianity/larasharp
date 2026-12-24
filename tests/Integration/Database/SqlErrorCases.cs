namespace Larasharp.Tests.Integration.Database;

/// <summary>Statements that fail on PostgreSQL, or that look as if they fail.</summary>
internal static class SqlErrorCases
{
    internal const string Schema = """
        create table e (
            id int primary key,
            a numeric(12, 2),
            b numeric(12, 2),
            n int,
            m int,
            big bigint,
            s smallint,
            d double precision,
            f double precision,
            res numeric(12, 2),
            t text,
            v varchar(5),
            day date,
            at timestamp,
            ok boolean
        );
        create table g (n int, m int, a numeric(6, 2), q int generated always as (n / m) stored, r numeric(6, 2) generated always as (round(a / m, 2)) stored, check (10 % n >= 0));
        create view ratios as select id, n / m as ratio from e;
        """;

    internal const string Rows = """
        insert into e (id, a, b, n, m, big, s, d, f, res, t, v, day, at, ok) values
            (1, 10, 0, 0, 0, 0, 0, 0, 0, 7.77, '1x', 'abc', '2026-01-31', '2026-01-31 10:00:00', true),
            (3, null, null, null, null, null, null, null, null, 9.99, null, null, null, null, null),
            (2, 9, 3, 2, 3, 4, 5, 6.5, 2, 8.88, '12', 'abcde', '9999-12-31', '9999-12-31 10:00:00', false);
        """;

    internal const string ReadAll = "select id, a, b, n, m, big, s, d, f, res, t, v from e order by id;";

    /// <summary>Expressions that fail for the row with zeros, or for each row.</summary>
    internal static readonly string[] FailingExpressions =
    [
        "round(a / b, 2)", "(a / n)::numeric(12, 2)", "coalesce(round(a / b, 2), 0)", "round(a / 0, 2)", "round(a / 0.00, 2)", "round((a + 1) / (b - b), 2)", "round(n / b, 2)", "round(a / b)",
        "round(0 / b, 2)", "round(1 / b, 2)", "round(a / b, 2) is null", "round(a / b, 2) + round(a / b, 2)", "case when round(a / b, 2) > 1 then 1 else 0 end", "abs(round(a / b, 2))",
        "round(a / (n * 0.5), 2)", "round(big / b, 1)::int", "round(sum(a) over (partition by id) / b, 2)", "greatest(1, round(a / b, 2))", "round(a / round(a / b, 2), 2)",
        "n / m", "n % m", "big / n", "big % n", "s / m", "d / f", "d / n", "a / f", "1 / f", "1 / 0", "7 % (m - m)", "coalesce(n / m, 5)", "d / 0", "d / 0.0", "1 / n > 0", "n / m is null", "(n / m)::text",
        "extract(day from day)::int / m", "n / (m * 1)", "10 / n / m", "-n / m", "d::numeric / n", "5::numeric / f", "id / nullif(n, 1)",
        "sqrt(-1 - d)", "ln(d)", "power(0, -1)", "t::int", "t::numeric(12, 2)", "t::double precision", "t::date", "t::boolean", "(d * 10000 + 40000)::smallint", "(big + 3000000000)::int",
        "a::numeric(3, 2)", "date '2026-13-01'", "timestamp '2026-01-01 25:00:00'", "day + '1 day'", "substr(t, 1, -1)", "left(t, 1 / n)",
        "'1.2.3'::numeric(12, 2)", "'1-2'::int", "''::int", "'1.5'::int", "'abc'::double precision", "'1.2.3'::double precision", "'maybe'::boolean", "'x'::uuid", "n = '1x'", "a = '1.2.3'", "d = '--1'",
        "date_trunc('foo', at)", "to_char(day, 'YYYY') || (1 / n)", "nullif(1 / n, 1)", "count(*) over () / n", "sum(n) over (partition by id) / m", "round(avg(n) over (partition by id) / m, 2)",
    ];

    /// <summary>Quotients that PostgreSQL calculates for each row, because the dividend is NULL or the divisor is never zero.</summary>
    internal static readonly string[] WorkingQuotients =
    [
        "round(null::numeric(12, 2) / b, 2)", "round(a / nullif(b, 0), 2)", "round(a / nullif(b, 0.00), 2)", "(a / nullif(n, 0))::numeric(12, 2)", "n / nullif(m, 0)", "big % nullif(n, 0)", "d / nullif(f, 0)",
        "null::int / n", "null::int % n", "null::double precision / f", "null::double precision / 0", "n / 2", "n % -3", "d / 0.5", "case when b <> 0 then round(a / b, 2) end", "case when m <> 0 then n / m else -1 end",
        "coalesce(n / nullif(m, 0), 0)", "nullif(n, 0) / m", "round(nullif(a, 10) / b, 2)", "round(sum(a) over () / 3, 2)", "round(avg(a) over (partition by n), 2)", "n / (m + 1)", "10 / (n + 1) / 2", "mod(id, 2)",
    ];

    /// <summary>Statements that fail for at least one row.</summary>
    internal static readonly string[] Failing =
    [
        "update e set res = round(a / b, 2)", "update e set n = round(a / b, 0)", "update e set (res, n) = (round(a / b, 2), 1)", "update e set d = d / f", "update e set n = n / m", "update e set n = n % m",
        "insert into e (id, a, n) select id + 10, round(a / b, 2), 1 from e", "delete from e where round(a / b, 2) is null", "delete from e where n / m is null",
        "insert into e (id, a) values (1, 1) on conflict (id) do update set res = round(e.a / e.b, 2)", "insert into e (id, n) values (10, 1 / 0)", "insert into e (id, a) values (10, round(1 / 0.0, 2))",
        "select round(sum(a) / sum(n - n), 2) from e", "select round(sum(a) / 0, 2) from e", "select round(avg(a) / 0, 2) from e", "select sum(n) / sum(n - n) from e", "select sum(d) / sum(n - n) from e",
        "insert into g (n, m, a) values (1, 0, null)", "insert into g (n, m, a) values (null, 0, 1)", "insert into g (n, m, a) values (0, 1, 1)", "select ratio from ratios", "select count(*) filter (where n / m > 1) from e",
        "select nth_value(n, 0) over (order by id) from e", "select ntile(m) over (order by id) from e", "select id from e limit -1", "select id from e offset -1", "select sum(id) over (order by id rows between -1 preceding and current row) from e",
        "with recursive r (x) as (select 3 union all select x - 1 + 0 / (x - 1) from r where x > 0) select x from r",
        "select id from e where n in (select n / m from e)", "select (select n / m from e where id = 1) from e", "update e set n = x.n / x.m from e x where x.id = e.id", "delete from e where id = 5 % n returning id",
        "select id from e order by 1 / n", "select id from e group by id, 5 / n", "select id from e where id > 0 and 5 % n = 1", "select 1 from e x join e y on x.n / y.n = 1", "select sum(n / m) from e", "select max(round(a / b, 2)) from e",
        "select id from e group by id having round(sum(a) / sum(b), 2) > 0", "update e set v = 'abcdef'", "update e set v = t || 'abcdef'", "update e set n = n + 2147483647", "update e set s = s + 32767",
        "update e set res = a * 1000000000", "update e set res = a * 10000000000", "update e set n = big + 3000000000", "update e set n = a * 1000000000", "update e set s = d * 100000", "update e set id = 1", "update e set id = null",
        "update e set n = '1x'", "update e set a = '1.2.3'", "update e set d = '1.2.3'", "update e set ok = 'maybe'", "update e set n = ''", "update e set day = '2026-02-30'", "update e set at = '2026-01-01 25:00:00'",
    ];

    /// <summary>Statements that fail on PostgreSQL with the given value of <c>@p</c>.</summary>
    internal static readonly (string Sql, object? Value)[] FailingWithParameter =
    [
        ("update e set res = @p::numeric(12, 2)", "1.2.3"), ("update e set res = @p::numeric(12, 2)", "1-2"), ("update e set res = @p::numeric(12, 2)", "--1"), ("update e set d = @p::double precision", "1.2.3"),
        ("update e set res = @p", "abc"), ("update e set d = @p", "1.2.3"), ("select id from e where a = @p", "1.2.3"), ("select id from e where n = @p", "abc"), ("select id from e where d < @p", "1x"),
        ("select a + @p from e", "1.2.3"), ("select d + @p from e", "abc"), ("select coalesce(d, @p) from e", "abc"), ("select n + @p from e", "abc"), ("select id from e where a in (@p, 2)", "1-2"),
        ("select round(a / @p::numeric(12, 2), 2) from e", 0m), ("select round(@p::numeric(12, 2) / b, 2) from e", 1m), ("select n / @p::int from e", 0), ("select n % @p::int from e", 0), ("select mod(n, @p::int) from e", 0),
        ("select n / @p from e", 0), ("select d / @p from e", 0.0), ("select d / @p::double precision from e", "0"), ("select a / @p::double precision from e", 0.0), ("select (a / @p::int)::numeric(12, 2) from e", 0),
        ("select @p::int", "1.5"), ("select @p::int", ""), ("select @p::int", 3000000000L), ("select @p::smallint", 40000), ("select @p::int / 0", 1), ("select @p::boolean", "maybe"), ("select @p::uuid", "x"),
        ("select @p::uuid", "a0eebc99-9c0b-4ef8-bb6d-6bb9bd380a1"), ("select @p::date", "2026-02-30"), ("select @p::date", "2026-13-01"), ("select @p::date", "x"), ("select @p::date", "2026-01-01x"), ("select @p::date", "0000-01-01"),
        ("select @p::timestamp", "2026-02-30"), ("select @p::timestamp", "2026-02-30T10:00:00.0000000"), ("select @p::timestamp", "2026-01-01T25:00:00.0000000"), ("select @p::timestamp", "2026-01-01T10:61:00.0000000"),
        ("select @p::timestamptz", "2026-02-30T10:00:00.0000000Z"), ("select @p::timestamptz", "2026-04-31"), ("select @p::timestamptz", "0000-01-01T10:00:00.0000000Z"),
        ("select id from e order by id limit @p", -1), ("select id from e order by id offset @p", -1), ("select id from e order by id limit @p::int - 5", 1), ("select id from e order by id limit 5 offset (0 - @p::int)", 1),
        ("select id from e where id = any(@p::int[])", new[] { "x" }), ("select id from e where n = any(@p::smallint[])", new[] { 40000 }), ("select ntile(@p::int) over (order by id) from e", 0),
        ("select date '9999-12-31' + (1 / @p::int)", 0),
    ];

    /// <summary>Returns text that looks like a number: digits with random signs, points, exponents, spaces and underscores.</summary>
    internal static string NextNumberText(SqlCaseRandom random)
    {
        const string characters = "0123456789015..--++eE _x";
        return string.Concat(Enumerable.Range(0, random.Next(0, 7)).Select(_ => characters[random.Next(characters.Length)]));
    }
}
