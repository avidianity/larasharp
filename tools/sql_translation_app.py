"""Translate an installed application to SQLite and compare its queries on SQLite and PostgreSQL."""

from datetime import datetime, timedelta
import os

from process import require, run
from services import application_postgres, postgres_settings, runs_linux_containers

DATABASE_URL = "SQL_TRANSLATION_DATABASE_URL"
RESULT_FILE = "SQL_TRANSLATION_RESULT_FILE"

TOOL_PROJECT = """<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup>
    <OutputType>Exe</OutputType>
    <TargetFramework>net11.0</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <RestorePackagesWithLockFile>false</RestorePackagesWithLockFile>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include="Larasharp.Database.Translation" />
  </ItemGroup>
</Project>
"""

TOOL_PROGRAM = """using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Targets;

return await SqlTranslation.RunAsync(args, options =>
{
    options.AddTarget(new SqliteTranslationTarget(new SqliteTranslationOptions { AllowApproximateNumeric = true }));
}).ConfigureAwait(false);
"""

CREATE_PRODUCTS = """-- +migrate Up
create table products (
    id bigint generated always as identity primary key,
    sku varchar(20) not null unique,
    price numeric(12, 2) not null default 9.995,
    discount numeric(5, 4) not null default 0,
    stock integer
);
create trigger products_history after insert or update or delete on products
for each row execute function history.capture();

-- +migrate Down
drop trigger products_history on products;
drop table products;
"""

REQUIRE_STOCK = """-- +migrate Up
alter table products alter column stock set not null;
alter table products add constraint products_price_check check (price >= 0);

-- +migrate Down
alter table products drop constraint products_price_check;
alter table products alter column stock drop not null;
"""

QUERIES = {
    "save": """insert into products (sku, price, discount, stock) values (@sku, @price, @discount, @stock)
on conflict (sku) do update set price = excluded.price * 1.075, stock = products.stock + excluded.stock
returning price;
""",
    "list": """select sku, round(price * (1 - discount), 2) as price, price * stock as value
from products
where price >= @minimum
order by price desc, sku collate "C";
""",
    "totals": """select sum(price) as total, round(avg(price), 2) as average, round(sum(price * stock) / sum(stock), 2) as weighted
from products;
""",
}

TEST_CLASS = """using System.Globalization;
using DemoApp.Tests.Support.Http;
using Larasharp.Framework.Database;
using Larasharp.Framework.Database.Contracts;
using Xunit;

namespace DemoApp.Tests.Feature;

public sealed class SqlTranslationTests
{
    [Fact]
    public async Task WriteQueryResults()
    {
        await using var app = TestApi.Create();
        await using var scope = app.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IDatabaseConnection>();
        var lines = new List<string>();
        foreach (var (sku, price, discount, stock) in new[]
        {
            ("pen", 0.15m, 0.1m, 7), ("desk", 1234567890.99m, 0.3333m, 1), ("cup", 4.05m, 0m, 3), ("pen", 0.2m, 0m, 5), ("cup", 2.6m, 0m, 1),
        })
        {
            // The history trigger on PostgreSQL requires an actor.
            var saved = await db.WithContextAsync(
                new DatabaseSessionContext("tests", "sql-translation"),
                scoped => scoped.ScalarFileAsync<decimal>(
                    "products.save", [("sku", sku), ("price", price), ("discount", discount), ("stock", stock)], TestApi.Cancellation),
                TestApi.Cancellation);
            lines.Add(Format("save", sku, saved));
        }

        lines.AddRange(await db.QueryFileAsync(
            "products.list", static row => Format("list", row.GetString(0), row.GetDecimal(1), row.GetDecimal(2)), [("minimum", 0.22m)], TestApi.Cancellation));
        lines.AddRange(await db.QueryFileAsync(
            "products.totals", static row => Format("totals", row.GetDecimal(0), row.GetDecimal(1), row.GetDecimal(2)), null, TestApi.Cancellation));
        await File.WriteAllLinesAsync(Environment.GetEnvironmentVariable("SQL_TRANSLATION_RESULT_FILE")!, lines, TestApi.Cancellation);
    }

    private static string Format(params object[] values) =>
        string.Join(' ', values.Select(static v => v is decimal d ? d.ToString("0.############", CultureInfo.InvariantCulture) : v));
}
"""

EXPECTED = [
    "save pen 0.15",
    "save desk 1234567890.99",
    "save cup 4.05",
    "save pen 0.22",
    "save cup 2.8",
    "list desk 823086412.92 1234567890.99",
    "list cup 2.8 11.2",
    "list pen 0.2 2.64",
    "totals 1234567894.01 411522631.34 72621641.46",
]


def _write(path, text):
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(text, encoding="utf-8")


def next_second(timestamp):
    """The second migration must sort after the generated one, and its timestamp must exist, also after second 59."""
    form = "%Y%m%d%H%M%S"
    return (datetime.strptime(timestamp, form) + timedelta(seconds=1)).strftime(form)


def _write_application(app_dir, version):
    props = app_dir / "Directory.Packages.props"
    entry = f'  <PackageVersion Include="Larasharp.Database.Translation" Version="{version}" />\n  </ItemGroup>'
    props.write_text(props.read_text(encoding="utf-8").replace("</ItemGroup>", entry, 1), encoding="utf-8")
    _write(app_dir / "tools/SqlTranslate/SqlTranslate.csproj", TOOL_PROJECT)
    _write(app_dir / "tools/SqlTranslate/Program.cs", TOOL_PROGRAM)
    created = next((app_dir / "database/migrations/pgsql").glob("*_create_products.sql"))
    _write(created, CREATE_PRODUCTS)
    changed = created.with_name(f"{next_second(created.name[:14])}_require_stock.sql")
    _write(changed, REQUIRE_STOCK)
    for name, sql in QUERIES.items():
        _write(app_dir / f"database/queries/pgsql/products.{name}.sql", sql)
    _write(app_dir / "tests/Feature/SqlTranslationTests.cs", TEST_CLASS)
    return created.name, changed.name


def _translate(app_dir, env, migrations):
    tool = ["dotnet", "run", "--project", "tools/SqlTranslate"]
    run(tool, cwd=app_dir, env=env)
    run([*tool, "--no-build", "--", "--check"], cwd=app_dir, env=env)
    generated = {path.name for path in (app_dir / "database/migrations/sqlite").glob("*.sql")}
    require(generated == set(migrations), f"Expected the SQLite migrations {sorted(migrations)}, found {sorted(generated)}.")


def _sqlite_settings(app_dir):
    return {"DB_CONNECTION": "sqlite", "DB_DATABASE": str(app_dir / "storage" / "translation.sqlite")}


def _run_queries(app_dir, env, settings):
    results = app_dir / "storage" / f"results-{settings['DB_CONNECTION']}.txt"
    env = {**env, **settings, RESULT_FILE: str(results)}
    for command in ("migrate", "migrate:rollback", "migrate"):
        run(["dotnet", "run", "--project", "app", "--no-build", "--", command], cwd=app_dir, env=env)
    run(["dotnet", "run", "--project", "tests", "--no-build", "--", "--filter-class", "DemoApp.Tests.Feature.SqlTranslationTests"],
        cwd=app_dir, env=env)
    lines = results.read_text(encoding="utf-8").splitlines()
    require(lines == EXPECTED, f"{settings['DB_CONNECTION']} returned {lines}, expected {EXPECTED}.")


def verify_translated_application(app_dir, version, env):
    """Run the translator on a new table and compare three queries on both databases."""
    run(["dotnet", "add", "app", "package", "Larasharp.Database.Sqlite", "--version", version], cwd=app_dir, env=env)
    migrations = _write_application(app_dir, version)
    _translate(app_dir, env, migrations)
    run(["dotnet", "build", "tests"], cwd=app_dir, env=env)
    _run_queries(app_dir, env, _sqlite_settings(app_dir))
    if not runs_linux_containers():
        print("Compared SQLite with the recorded PostgreSQL results, because this system runs no PostgreSQL container.")
        return
    with application_postgres(DATABASE_URL):
        _run_queries(app_dir, env, postgres_settings(DATABASE_URL))
