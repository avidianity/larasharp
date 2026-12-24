using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Larasharp.Framework.Database.Drivers;
using Larasharp.Framework.Database.Parsing;
using Larasharp.Framework.Database.Targets;
using Larasharp.Tests.Support.Database;
using System.Globalization;
using Xunit;

namespace Larasharp.Tests.Integration.Database;

/// <summary>Translates a 40-migration, 60-query shop application corpus and executes all translated queries against both PostgreSQL and SQLite.</summary>
[Trait("Category", "Integration")]
public sealed class SqlTranslationShopCorpusTests
{
    private static readonly int[] SampleIds = [1, 2];

    [Fact(SkipUnless = nameof(DatabaseTests.Configured), SkipType = typeof(DatabaseTests), Skip = "Set TEST_DATABASE_URL to a disposable PostgreSQL server.")]
    public Task ShopCorpus40MigrationsAnd60QueriesTranslateAndMatchOnBothDatabases() =>
        TemplateDatabase.RunAsync(
            Environment.GetEnvironmentVariable("TEST_DATABASE_URL")!,
            async pgConnString =>
            {
                var ct = TestContext.Current.CancellationToken;
                var migrations = BuildShopMigrations();
                var queries = BuildShopQueries();
                Assert.Equal(40, migrations.Length);
                Assert.Equal(60, queries.Length);

                var defaultTarget = new SqliteTranslationTarget();
                var binaryTarget = new SqliteTranslationTarget(new SqliteTranslationOptions { AllowBinaryTextOrder = true });

                var parsedMigs = migrations
                    .Select(static (m, i) => Parse(SqlFileKind.Migration, $"20260101{(i + 1):000000}_{m.Name}.sql", m.Sql))
                    .ToList();

                var migTranslated = 0;
                var runnableMigs = new List<(string Name, string PgSql, string SqliteSql)>();
                var catalogFiles = new List<ParsedSqlFile>();
                for (var i = 0; i < parsedMigs.Count; i++)
                {
                    var probe = new List<ParsedSqlFile>(catalogFiles) { parsedMigs[i] };
                    var outputs = defaultTarget.TranslateAll(probe);
                    if (outputs[^1].Succeeded)
                    {
                        migTranslated++;
                        catalogFiles.Add(parsedMigs[i]);
                        runnableMigs.Add((migrations[i].Name, migrations[i].Sql, StripDirectives(outputs[^1].RenderedBody!)));
                    }
                }

                var defaultQueriesOk = 0;
                var binaryQueriesOk = 0;
                var runnableQueries = new List<(string Name, string PgSql, string SqliteSql, (string, object?)[]? Params)>();
                foreach (var q in queries)
                {
                    var parsedQ = Parse(SqlFileKind.Query, q.Name + ".sql", q.Sql);
                    var probe = new List<ParsedSqlFile>(catalogFiles) { parsedQ };
                    var defOut = defaultTarget.TranslateAll(probe)[^1];
                    if (defOut.Succeeded)
                        defaultQueriesOk++;
                    var binOut = binaryTarget.TranslateAll(probe)[^1];
                    if (binOut.Succeeded)
                    {
                        binaryQueriesOk++;
                        if (q.Executable)
                            runnableQueries.Add((q.Name, q.Sql, StripDirectives(binOut.RenderedBody!), q.Params));
                    }
                }

                Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"[SHOP-CORPUS] Migrations: {migTranslated}/40 ({migTranslated * 100.0 / 40:F1}%), Queries (default): {defaultQueriesOk}/60 ({defaultQueriesOk * 100.0 / 60:F1}%), Queries (AllowBinaryTextOrder): {binaryQueriesOk}/60 ({binaryQueriesOk * 100.0 / 60:F1}%), ExecutedOnBoth: {runnableQueries.Count}"));

                Assert.True(migTranslated >= 30, $"Expected >=30/40 shop migrations to translate, got {migTranslated}.");
                Assert.True(defaultQueriesOk >= 45, $"Expected >=45/60 shop queries to translate with defaults, got {defaultQueriesOk}.");
                Assert.True(binaryQueriesOk >= 50, $"Expected >=50/60 shop queries to translate with AllowBinaryTextOrder, got {binaryQueriesOk}.");

                var seedPg = BuildSeedSql();
                var seedProbe = new List<ParsedSqlFile>(catalogFiles) { Parse(SqlFileKind.Query, "seed.sql", seedPg) };
                var seedOut = defaultTarget.TranslateAll(seedProbe)[^1];
                Assert.True(seedOut.Succeeded, string.Join('\n', seedOut.Diagnostics.Select(static d => d.Format())));
                var seedSq = StripDirectives(seedOut.RenderedBody!);

                await VerifyOnBothDatabasesAsync(pgConnString, runnableMigs, seedPg, seedSq, runnableQueries, ct).ConfigureAwait(false);
            },
            TestContext.Current.CancellationToken);

    private static async Task VerifyOnBothDatabasesAsync(
        string pgConnString,
        List<(string Name, string PgSql, string SqliteSql)> migrations,
        string seedPg,
        string seedSq,
        List<(string Name, string PgSql, string SqliteSql, (string, object?)[]? Params)> queries,
        CancellationToken ct)
    {
        var pgDriver = new PostgresDatabaseDriver();
        var sqliteDriver = new SqliteDatabaseDriver();
        var pgOpts = DatabaseConnectionOptions.FromConnectionString("default", "pgsql", pgConnString);
        var sqOpts = DatabaseConnectionOptions.FromConnectionString("default", "sqlite", "Data Source=:memory:");

        var pgDs = pgDriver.CreateDataSource(pgOpts);
        await using (pgDs.ConfigureAwait(false))
        {
            var sqDs = sqliteDriver.CreateDataSource(sqOpts);
            await using (sqDs.ConfigureAwait(false))
            {
                var pgConn = await pgDs.OpenConnectionAsync(ct).ConfigureAwait(false);
                await using (pgConn.ConfigureAwait(false))
                {
                    var sqConn = await sqDs.OpenConnectionAsync(ct).ConfigureAwait(false);
                    await using (sqConn.ConfigureAwait(false))
                    {
                        foreach (var (_, pgSql, sqSql) in migrations)
                        {
                            await SqlTranslationMatrixAndGeneratorTests.ExecuteRawAsync(pgConn, pgSql, ct).ConfigureAwait(false);
                            await SqlTranslationMatrixAndGeneratorTests.ExecuteRawAsync(sqConn, sqSql, ct).ConfigureAwait(false);
                        }

                        await SqlTranslationMatrixAndGeneratorTests.ExecuteRawAsync(pgConn, seedPg, ct).ConfigureAwait(false);
                        await SqlTranslationMatrixAndGeneratorTests.ExecuteRawAsync(sqConn, seedSq, ct).ConfigureAwait(false);

                        foreach (var (name, pgSql, sqSql, parameters) in queries)
                        {
                            var pgRows = await SqlTranslationMatrixAndGeneratorTests.QueryRowsAsync(pgConn, pgDriver, pgSql, parameters, ct).ConfigureAwait(false);
                            var sqRows = await SqlTranslationMatrixAndGeneratorTests.QueryRowsAsync(sqConn, sqliteDriver, sqSql, parameters, ct).ConfigureAwait(false);
                            Assert.Null(pgRows.Error);
                            Assert.Null(sqRows.Error);
                            Assert.True(pgRows.Columns.SequenceEqual(sqRows.Columns, StringComparer.Ordinal),
                                $"[{name}] Column mismatch: PG=[{string.Join(", ", pgRows.Columns)}] SQLite=[{string.Join(", ", sqRows.Columns)}]");
                            Assert.True(pgRows.Rows.SequenceEqual(sqRows.Rows, StringComparer.Ordinal),
                                $"[{name}] Row mismatch: PG=[{string.Join("; ", pgRows.Rows)}] SQLite=[{string.Join("; ", sqRows.Rows)}]");
                        }
                    }
                }
            }
        }
    }

    private static ParsedSqlFile Parse(SqlFileKind kind, string fileName, string sql)
    {
        var folder = kind == SqlFileKind.Migration ? "migrations" : "queries";
        var (parsed, errors) = PostgresSourceParser.ParseFile($"database/{folder}/pgsql/{fileName}", fileName, kind, "pgsql", sql);
        Assert.Empty(errors);
        return parsed!;
    }

    private static string StripDirectives(string sql) =>
        string.Join('\n', sql.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Split('\n')
            .Where(static l => !l.TrimStart().StartsWith("-- +migrate", StringComparison.OrdinalIgnoreCase)));

    private static string BuildSeedSql() => """
        insert into categories (id, parent_id, slug, name) values (1, null, 'root', 'All'), (2, 1, 'books', 'Books'), (3, 2, 'fiction', 'Fiction'), (4, 1, 'hardware', 'Hardware');
        insert into customers (id, email, full_name, tier, created_at) values
            (1, 'alice@shop.test', 'Alice', 'vip', '2026-01-10T09:00:00.000000Z'),
            (2, 'bob@shop.test', 'Bob', 'standard', '2026-02-15T14:30:00.000000Z'),
            (3, 'carol@shop.test', null, 'standard', '2026-03-01T08:00:00.000000Z');
        insert into products (id, category_id, sku, title, price_cents, stock, active, meta) values
            (1, 3, 'BK-01', 'Novel A', 1999, 50, true, '{"brand":"Acme","weight":300}'),
            (2, 3, 'BK-02', 'Novel B', 2499, 0, true, '{"brand":"Acme","weight":450}'),
            (3, 4, 'HW-01', 'Cable', 999, 120, true, '{"brand":"WireCo","weight":50}'),
            (4, 4, 'HW-02', 'Legacy Hub', 4999, 5, false, '{"brand":"WireCo","weight":200}');
        insert into orders (id, customer_id, status, placed_on, placed_at, total_cents) values
            (1, 1, 'paid', '2026-01-15', '2026-01-15T10:00:00.000000', 4498),
            (2, 1, 'paid', '2026-02-20', '2026-02-20T12:15:00.000000', 1999),
            (3, 2, 'pending', '2026-03-05', '2026-03-05T16:45:00.000000', 999);
        insert into order_items (id, order_id, product_id, qty, unit_cents) values
            (1, 1, 1, 1, 1999), (2, 1, 2, 1, 2499), (3, 2, 1, 1, 1999), (4, 3, 3, 1, 999);
        insert into coupons (id, code, discount_cents, expires_on) values (1, 'SAVE10', 1000, '2026-12-31'), (2, 'OLD', 500, '2025-01-01');
        insert into reviews (id, product_id, customer_id, rating, body) values (1, 1, 1, 5, 'Great read'), (2, 1, 2, 4, 'Solid'), (3, 3, 2, 3, 'Works');
        insert into warehouses (id, code, city) values (1, 'WH-EAST', 'Boston'), (2, 'WH-WEST', 'Seattle');
        insert into stock_levels (warehouse_id, product_id, qty) values (1, 1, 30), (2, 1, 20), (1, 3, 120);
        insert into shipments (id, order_id, carrier, shipped_at) values (1, 1, 'UPS', '2026-01-16T08:00:00.000000');
        insert into refunds (id, order_id, amount_cents, reason) values (1, 2, 500, 'late');
        insert into tags (id, slug) values (1, 'featured'), (2, 'clearance');
        insert into product_tags (product_id, tag_id) values (1, 1), (3, 1), (4, 2);
        """;

    private static (string Name, string Sql)[] BuildShopMigrations() =>
    [
        ("categories", "create table categories (id int primary key, parent_id int references categories(id), slug text collate \"C\" not null unique, name text not null);"),
        ("customers", "create table customers (id int primary key, email text collate \"C\" not null unique, full_name text, tier text collate \"C\" not null default 'standard', created_at timestamptz not null default now());"),
        ("products", "create table products (id int primary key, category_id int not null references categories(id), sku varchar(32) collate \"C\" not null unique, title text not null, price_cents bigint not null check (price_cents >= 0), stock int not null default 0, active boolean not null default true, meta jsonb not null);"),
        ("orders", "create table orders (id int primary key, customer_id int not null references customers(id), status text collate \"C\" not null check (status <> ''), placed_on date not null, placed_at timestamp not null, total_cents bigint not null check (total_cents >= 0));"),
        ("order_items", "create table order_items (id int primary key, order_id int not null references orders(id) on delete cascade, product_id int not null references products(id), qty int not null check (qty > 0), unit_cents bigint not null check (unit_cents >= 0));"),
        ("coupons", "create table coupons (id int primary key, code text collate \"C\" not null unique, discount_cents bigint not null check (discount_cents > 0), expires_on date not null);"),
        ("reviews", "create table reviews (id int primary key, product_id int not null references products(id) on delete cascade, customer_id int not null references customers(id), rating smallint not null check (rating between 1 and 5), body text);"),
        ("warehouses", "create table warehouses (id int primary key, code text collate \"C\" not null unique, city text not null);"),
        ("stock_levels", "create table stock_levels (warehouse_id int not null references warehouses(id), product_id int not null references products(id), qty int not null default 0, primary key (warehouse_id, product_id));"),
        ("shipments", "create table shipments (id int primary key, order_id int not null references orders(id), carrier text not null, shipped_at timestamp not null);"),
        ("refunds", "create table refunds (id int primary key, order_id int not null references orders(id), amount_cents bigint not null check (amount_cents > 0), reason text);"),
        ("tags", "create table tags (id int primary key, slug text collate \"C\" not null unique);"),
        ("product_tags", "create table product_tags (product_id int not null references products(id) on delete cascade, tag_id int not null references tags(id) on delete cascade, primary key (product_id, tag_id));"),
        ("idx_orders_customer", "create index on orders (customer_id, placed_on);"),
        ("idx_products_cat", "create index idx_products_category_active on products (category_id) where active is true;"),
        ("idx_reviews_prod", "create index on reviews (product_id);"),
        ("idx_items_order", "create index on order_items (order_id);"),
        ("idx_customers_email_lower", "create index idx_customers_email_lower on customers (lower(email));"),
        ("comments", "comment on table orders is 'Customer orders';"),
        ("add_customer_note", "alter table customers add column if not exists notes text;"),
        ("add_customer_note_again", "alter table customers add column if not exists notes text;"),
        ("drop_customer_note", "alter table customers drop column if exists notes;"),
        ("drop_missing_col", "alter table customers drop column if exists nonexistent;"),
        ("add_product_badge", "alter table products add column badge varchar(16);"),
        ("widen_product_badge", "alter table products alter column badge type varchar(32);"),
        ("drop_product_badge", "alter table products drop column badge;"),
        ("temp_table", "create table temp_promo (id int primary key, code text unique, val int check (val > 0));"),
        ("drop_default_unique", "alter table temp_promo drop constraint temp_promo_code_key;"),
        ("drop_default_check", "alter table temp_promo drop constraint temp_promo_val_check;"),
        ("drop_temp_promo", "drop table if exists temp_promo;"),
        ("view_active_products", "create view active_products as select id, sku, title, price_cents from products where active is true;"),
        ("view_order_totals", "create view customer_order_totals as select customer_id, count(*) as order_count, coalesce(sum(total_cents), 0) as spent_cents from orders group by customer_id;"),
        ("cart_table", "create table carts (id int primary key, customer_id int references customers(id), updated_at timestamptz not null default now());"),
        ("cart_items", "create table cart_items (id int primary key, cart_id int not null references carts(id) on delete cascade, product_id int not null references products(id), qty int not null check (qty > 0));"),
        ("drop_cart_tables", "drop table carts, cart_items;"),
        // 5 realistic PostgreSQL-only migrations that remain refused
        ("pg_enum_status", "create type order_state as enum ('draft', 'paid', 'shipped');"),
        ("pg_decimal_ledger", "create table ledger (id bigint primary key, amount numeric(12, 2) not null);"),
        ("pg_trigger_audit", "create function audit_orders() returns trigger language plpgsql as $$ begin return new; end; $$;"),
        ("pg_gin_search", "create index idx_products_meta_gin on products using gin (meta);"),
        ("pg_rls_orders", "alter table orders enable row level security;"),
    ];

    private static (string Name, string Sql, bool Executable, (string, object?)[]? Params)[] BuildShopQueries() =>
    [
        ("q01_active_products", "select id, sku, title, price_cents from products where active is true order by id asc;", true, null),
        ("q02_product_by_ids_any", "select id, sku from products where id = any(@ids) order by id asc;", true, [("ids", SampleIds)]),
        ("q03_product_exclude_all", "select id, sku from products where id <> all(@ids) order by id asc;", true, [("ids", SampleIds)]),
        ("q04_customer_spend_sum", "select customer_id, coalesce(sum(total_cents), 0)::bigint as total from orders group by customer_id order by customer_id asc;", true, null),
        ("q05_high_spenders", "select customer_id from orders group by customer_id having sum(total_cents) > 2000 order by customer_id asc;", true, null),
        ("q06_orders_by_month_trunc", "select id, date_trunc('month', placed_at) as m from orders order by id asc;", true, null),
        ("q07_orders_by_week_trunc", "select id, date_trunc('week', placed_at) as w from orders order by id asc;", true, null),
        ("q08_orders_by_quarter", "select id, date_trunc('quarter', placed_at) as q from orders order by id asc;", true, null),
        ("q09_extract_order_parts", "select id, extract(year from placed_on)::int as y, extract(month from placed_on)::int as m, extract(dow from placed_on)::int as dow from orders order by id asc;", true, null),
        ("q10_extract_utc_created", "select id, extract(day from created_at at time zone 'UTC')::int as d from customers order by id asc;", true, null),
        ("q11_to_char_ym", "select id, to_char(placed_on, 'YYYY-MM') as ym, placed_on::text as dtxt from orders order by id asc;", true, null),
        ("q12_coupon_plus_month", "select id, expires_on + interval '1 month' as extended from coupons order by id asc;", true, null),
        ("q13_order_plus_year", "select id, placed_at + interval '1 year' as anniversary from orders order by id asc;", true, null),
        ("q14_keyset_page", "select id, total_cents from orders where (total_cents, id) < (@amt, @id) order by total_cents desc, id desc;", true, [("amt", 4498L), ("id", 2)]),
        ("q15_top_product_per_cat", "select * from (select id, category_id, price_cents, row_number() over (partition by category_id order by price_cents desc, id asc) as rn from products) x where rn = 1 order by category_id asc;", true, null),
        ("q16_category_tree", "with recursive tree(id, name, depth) as (select id, name, 0 from categories where parent_id is null union all select c.id, c.name, t.depth + 1 from categories c join tree t on c.parent_id = t.id) select id, depth from tree order by depth asc, id asc;", true, null),
        ("q17_latest_order_per_cust", "select distinct on (customer_id) customer_id, id, total_cents from orders order by customer_id asc, placed_at desc, id desc;", true, null),
        ("q18_rolling_order_sum", "select id, (sum(total_cents) over (order by id rows between 1 preceding and current row))::bigint as rolling from orders order by id asc;", true, null),
        ("q19_position_and_concat_ws", "select id, position('-' in sku) as dash, concat_ws(': ', sku, title) as label from products order by id asc;", true, null),
        ("q20_optional_email_filter", "select id from customers where (@email::text is null or email = @email) order by id asc;", true, [("email", (string?)null)]),
        ("q21_optional_email_match", "select id from customers where (@email::text is null or email = @email) order by id asc;", true, [("email", "alice@shop.test")]),
        ("q22_json_brand_extract", "select id, meta->>'brand' as brand from products where meta->>'brand' = 'Acme' order by id asc;", true, null),
        ("q23_like_sku_prefix", "select id from products where sku like 'BK-%' order by id asc;", true, null),
        ("q24_ilike_title", "select id from products where title ilike '%novel%' order by id asc;", true, null),
        ("q25_filter_aggregate", "select count(*) as total, count(*) filter (where active is true) as active_cnt from products;", true, null),
        ("q26_string_agg_skus", "select category_id, string_agg(sku, ',' order by sku asc) as skus from products group by category_id order by category_id asc;", true, null),
        ("q27_coalesce_customer_name", "select id, coalesce(full_name, 'Guest') as display_name from customers order by id asc;", true, null),
        ("q28_greatest_stock", "select id, greatest(stock, 10) as floor_stock from products order by id asc;", true, null),
        ("q29_nullif_zero_stock", "select id, nullif(stock, 0) as avail from products order by id asc;", true, null),
        ("q30_case_tier_label", "select id, case when tier = 'vip' then 1 else 0 end as is_vip from customers order by id asc;", true, null),
        ("q31_left_join_reviews", "select p.id, count(r.id) as review_cnt from products p left join reviews r on r.product_id = p.id group by p.id order by p.id asc;", true, null),
        ("q32_exists_shipped", "select id from orders o where exists (select 1 from shipments s where s.order_id = o.id) order by id asc;", true, null),
        ("q33_not_exists_refund", "select id from orders o where not exists (select 1 from refunds r where r.order_id = o.id) order by id asc;", true, null),
        ("q34_in_subquery", "select id from products where category_id in (select id from categories where parent_id = 1) order by id asc;", true, null),
        ("q35_union_all_codes", "select sku as code from products union all select code from coupons;", false, null),
        ("q36_except_untagged", "select id from products except select product_id from product_tags order by 1 asc;", true, null),
        ("q37_intersect_reviewed", "select id from products intersect select product_id from reviews order by 1 asc;", true, null),
        ("q38_avg_rating", "select product_id, avg(rating)::double precision as avg_rating from reviews group by product_id order by product_id asc;", true, null),
        ("q39_min_max_price", "select min(price_cents) as low, max(price_cents) as high from products;", true, null),
        ("q40_date_diff_days", "select id, expires_on - '2026-01-01'::date as days_left from coupons order by id asc;", true, null),
        ("q41_date_compare_param", "select id from orders where placed_on < @cutoff order by id asc;", true, [("cutoff", new DateTime(2026, 2, 20, 10, 0, 0, DateTimeKind.Utc))]),
        ("q42_tz_compare_dateonly", "select id from customers where created_at >= @since order by id asc;", true, [("since", new DateOnly(2026, 2, 1))]),
        ("q43_view_active_products", "select id, sku from active_products order by id asc;", true, null),
        ("q44_view_customer_totals", "select customer_id, order_count from customer_order_totals order by customer_id asc;", true, null),
        ("q45_multi_join_items", "select o.id, p.sku, oi.qty from orders o join order_items oi on oi.order_id = o.id join products p on p.id = oi.product_id order by o.id asc, oi.id asc;", true, null),
        ("q46_warehouse_stock_sum", "select product_id, sum(qty) as total_qty from stock_levels group by product_id order by product_id asc;", true, null),
        ("q47_named_window", "select id, (sum(total_cents) over w)::bigint as cust_total from orders window w as (partition by customer_id) order by id asc;", true, null),
        ("q48_distinct_carriers", "select distinct carrier from shipments;", true, null),
        ("q49_limit_offset", "select id from products order by price_cents desc, id asc limit 2 offset 1;", true, null),
        ("q50_cte_order_lines", "with line_totals as (select order_id, (qty * unit_cents) as line_cents from order_items) select order_id, sum(line_cents)::bigint as subtotal from line_totals group by order_id order by order_id asc;", true, null),
        // 3 queries requiring AllowBinaryTextOrder (locale text ORDER BY without COLLATE "C")
        ("q51_order_by_title", "select id, title from products order by title asc;", true, null),
        ("q52_order_by_city", "select id, city from warehouses order by city asc;", true, null),
        ("q53_order_by_carrier", "select id, carrier from shipments order by carrier asc;", true, null),
        // 2 DML queries (translated, not executed as SELECT)
        ("q54_delete_using_expired", "delete from product_tags using products where product_tags.product_id = products.id and products.active is false returning product_tags.product_id;", false, null),
        ("q55_update_multi_assign", "update products set (stock, active) = (0, false) where id = 4 returning id;", false, null),
        // 5 realistic PostgreSQL-only queries that remain refused
        ("q56_pg_for_update_skip", "select id from orders where status = 'pending' order by id asc limit 1 for update skip locked;", false, null),
        ("q57_pg_jsonb_contains", "select id from products where meta @> '{\"brand\":\"Acme\"}';", false, null),
        ("q58_pg_regex_match", "select id from products where sku ~ '^BK-[0-9]+$';", false, null),
        ("q59_pg_advisory_lock", "select pg_advisory_xact_lock(1);", false, null),
        ("q60_pg_groups_frame", "select id, sum(total_cents) over (order by id groups between 1 preceding and current row) from orders;", false, null),
    ];
}
