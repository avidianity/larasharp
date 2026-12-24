using static Larasharp.Tests.Integration.Database.SqlResultOutcome;

namespace Larasharp.Tests.Integration.Database;

/// <summary>Ordinary reports, which must translate without a refusal and give the same result on both databases.</summary>
internal static class SqlReportCases
{
    internal const string Schema = """
        create table t (id int primary key, g int, n int, m int, a numeric(12, 2), b numeric(12, 2));
        create table sales (id int primary key, region text not null, sold_on date not null, quantity int not null, amount numeric(12, 2) not null, cost numeric(12, 2));
        create view units as select g, sum(n)::int as units, sum(m)::int as visits from t group by g;
        create view rates as select g, units * 100 / visits as rate from units where visits > 0;
        create view money as select g, sum(a) as revenue, sum(b) as cost from t group by g;
        create view ratios as select g, round(revenue / cost, 2) as ratio from money where cost > 0;
        insert into t values
            (1, 1, 6, 3, 60.50, 30.25), (2, 1, 5, 1, 10.00, 2.50), (3, 2, 4, 0, 40.00, 0), (4, 2, 1, 0, 0.99, 0),
            (5, 3, 7, 2, 70.10, 69.90), (6, 3, 1, 2, 1.00, 0.10), (7, 4, 0, 0, 0, 0), (8, 5, null, null, null, null);
        insert into sales values
            (1, 'north', '2026-01-05', 2, 100.00, 60.00), (2, 'north', '2026-01-20', 1, 49.99, null), (3, 'south', '2026-01-31', 5, 500.00, 410.10),
            (4, 'north', '2026-02-02', 3, 150.00, 90.00), (5, 'south', '2026-02-14', 1, 99.95, 70.00), (6, 'south', '2026-03-01', 4, 0.00, 12.00),
            (7, 'east', '2026-03-09', 2, 20.10, 20.10), (8, 'north', '2026-03-30', 6, 310.45, 200.00);
        """;

    private const string Grouped = "with s as (select g, sum(n)::int as units, sum(m)::int as visits from t group by g), r as (select g, units * 100 / visits as rate from s where visits > 0) ";
    private const string Money = "with s as (select g, sum(a) as revenue, sum(b) as cost from t group by g), r as (select g, round(revenue / cost, 2) as ratio from s where cost > 0) ";
    private const string Margin = "with s as (select g, sum(a) as revenue, sum(b) as cost from t group by g), r as (select g, round((revenue - cost) * 100 / revenue, 1) as margin from s where revenue > 0) ";
    private const string Months = "with m as (select date_trunc('month', sold_on::timestamp)::date as month, sum(amount) as total, count(*)::int as orders from sales group by 1) ";

    /// <summary>Quotients of grouped totals with a filter that excludes a zero.</summary>
    internal static readonly SqlResultCase[] Ratios =
    [
        new(Same, Grouped + "select g, rate from r where rate > 10 order by g;"),
        new(Same, Grouped + "select g, rate, rank() over (order by rate desc) as place from r where rate > 10 order by g;"),
        new(Same, Grouped + "select sum(rate) as x from r where rate > 10;"),
        new(Same, Grouped + "select g, rate from r where rate > 10 union all select g, rate from r where rate < 300 order by g, rate;"),
        new(Same, Grouped + "select r.g, r.rate, s.units from r join s on s.g = r.g where r.rate > 10 and s.units > 5 order by r.g;"),
        new(Same, Grouped + "select a.g, b.g as h from r a join r b on a.rate > b.rate where b.rate > 10 order by a.g, b.g;"),
        new(Same, Money + "select g, ratio from r where ratio > 1 order by g;"),
        new(Same, Margin + "select g, margin from r where margin >= 20 order by g;"),
        new(Same, "select g, rate from rates where rate > 10 order by g;"),
        new(Same, "select g, rate, rank() over (order by rate desc) as place from rates where rate > 10 order by g;"),
        new(Same, "select sum(rate) as x from rates where rate > 10;"),
        new(Same, "select g, rate from rates where rate > 10 union all select g, rate from rates where rate < 300 order by g, rate;"),
        new(Same, "select g, ratio from ratios where ratio > 1 order by g;"),
        new(Same, "select q.g, q.rate from (select g, units * 100 / visits as rate from (select g, sum(n)::int as units, sum(m)::int as visits from t group by g) s where visits > 0) q where q.rate > 10 order by q.g;"),
        new(Same, "with s as (select g, sum(n)::int as units, sum(m)::int as visits from t group by g) select s.g, s.units / s.visits as x from s where s.units / s.visits > 1 and s.visits > 0 order by s.g;"),
        new(Same, "select region, round(sum(amount) / sum(quantity), 2) as price from sales group by region having sum(quantity) > 0 order by region collate \"C\";"),
        new(Same, "with r as (select region, round(sum(amount - cost) * 100 / nullif(sum(amount), 0), 1) as margin from sales group by region) select region, margin from r where margin >= 5 order by margin desc, region collate \"C\";"),
        new(Same, "with r as (select region, count(*) filter (where amount > 90)::int * 100 / count(*)::int as share from sales group by region) select region, share from r where share > 30 order by region collate \"C\";"),
    ];

    /// <summary>Comparisons with the previous or the first row.</summary>
    internal static readonly SqlResultCase[] Changes =
    [
        new(Same, "with m as (select g, sum(a) as x from t group by g) select g, lag(x) over (order by g) as y from m order by g;"),
        new(Same, "with m as (select g, sum(n)::int as n from t group by g) select t.id, lag(t.n) over (order by t.id) as y from t join m on m.g = t.g order by t.id;"),
        new(Same, "select g, lag(count(*)::int) over (order by g) as y from t group by g order by g;"),
        new(Same, "select g, lag(sum(n)::int) over (order by g) as y from t group by g order by g;"),
        new(Same, "select g, lag(round(avg(a), 2)) over (order by g) as y from t group by g order by g;"),
        new(Same, "select g, lead(sum(n)::int, 2, -1) over (order by g) as y from t group by g order by g;"),
        new(Same, "select g, first_value(round(avg(a), 2)) over (order by g) as y from t group by g order by g;"),
        new(Same, "select g, last_value(sum(n)::int) over (order by g rows between unbounded preceding and unbounded following) as y from t group by g order by g;"),
        new(Same, Months + "select month, total, total - lag(total) over (order by month) as change from m order by month;"),
        new(Same, Months + "select month, total, lag(total, 1, 0) over (order by month) as previous from m order by month;"),
        new(Same, Months + ", c as (select month, total, lag(total) over (order by month) as previous from m) select month, round((total - previous) * 100 / previous, 1) as growth from c where previous > 0 order by month;"),
        new(Same, Months + ", c as (select month, orders, lag(orders) over (order by month) as previous from m) select month, orders - previous as change from c where previous is not null order by month;"),
        new(Same, "with m as (select region, date_trunc('month', sold_on::timestamp)::date as month, sum(quantity)::int as quantity from sales group by region, 2) select region, month, quantity - lag(quantity, 1, 0) over (partition by region order by month) as change from m order by region collate \"C\", month;"),
    ];

    /// <summary>Running totals, rankings and pages.</summary>
    internal static readonly SqlResultCase[] Lists =
    [
        new(Same, Months + "select month, sum(total) over (order by month) as running from m order by month;"),
        new(Same, "select id, sum(amount) over (partition by region order by sold_on, id) as running from sales order by id;"),
        new(Same, "select id, round(avg(amount) over (order by id rows between 2 preceding and current row), 2) as moving from sales order by id;"),
        new(Same, "select region, sum(amount) as total from sales group by region order by total desc limit 2;"),
        new(Same, "select region, id, place from (select region, id, row_number() over (partition by region order by amount desc, id) as place from sales) q where place <= 2 order by region collate \"C\", place;"),
        new(Same, Months + "select month, total from m order by total desc, month limit 1 offset 1;"),
        new(Same, "select id, amount from sales order by sold_on desc, id limit @p;", Parameters: [("p", 3)]),
        new(Same, "select id, amount from sales order by sold_on desc, id limit @p offset @p;", Parameters: [("p", 2L)]),
        new(Same, "select id, amount from sales where amount > @p::numeric(12, 2) order by amount desc, id limit 3;", Parameters: [("p", 50.5m)]),
        new(Same, "select region, count(*) as orders, count(distinct sold_on) as days, min(amount) as low, max(amount) as high from sales where sold_on >= '2026-01-10' group by region having count(*) > 1 order by region collate \"C\";"),
    ];

    /// <summary>Calculations with decimal constants.</summary>
    internal static readonly SqlResultCase[] Constants =
    [
        new(Same, "select sum(0.1) as x from sales where id <= 3;"),
        new(Same, "with r as (select 0.1 as rate) select t.id, t.n * r.rate as x from t, r order by t.id;"),
        new(Same, "with r as (select 0.075 as rate) select s.id, round(s.amount * r.rate, 2) as tax from sales s cross join r order by s.id;"),
        new(Same, "select sum(case when amount > 90 then 0.1 else 0.25 end) as x from sales;"),
        new(Same, "with v (id, rate) as (values (1, 0.1), (2, 0.2), (3, 0.25)) select sum(rate) as x from v;"),
        new(Same, "select sum(x) as x from (select 0.1 as x union all select 0.2 union all select 0.3) q;"),
    ];
}
