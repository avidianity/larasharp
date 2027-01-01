"""Build and run the code of docs/tenancy.md, docs/cells.md and docs/cells-guide.md in freshly installed applications."""

from datetime import datetime, timedelta, timezone
import json
from pathlib import Path
import re
import shlex
import subprocess
import sys

from process import require
from services import application_postgres, postgres_settings, runs_linux_containers

ROOT = Path(__file__).resolve().parents[1]
GUIDE = ROOT / "docs/tenancy.md"
CELLS_GUIDE = ROOT / "docs/cells.md"
FIRST_CELLS_GUIDE = ROOT / "docs/cells-guide.md"
CELLS_DATABASE = "CELLS_GUIDE_DATABASE_URL"
CELLS_INSTALL = "dotnet run --project app -- cell:install"
# The commands that only read the settings and files of an application never connect to this server.
NO_POSTGRES = {"DB_CONNECTION": "pgsql", "DB_HOST": "127.0.0.1", "DB_PORT": "1", "DB_DATABASE": "none", "DB_USERNAME": "none", "DB_PASSWORD": "none"}
GUIDE_NAME = "MyApp"
BLOCK = re.compile(r"^```(\w+)\n(.*?)^```$", re.MULTILINE | re.DOTALL)
FILE_NAME = re.compile(r"`([\w/]+\.cs)`")
# A guide lets the reader put the current time into the name of a migration, so it sorts after the ones of the packages.
MIGRATION = re.compile(r"""^cat > "([\w/]+)/\$\(date -u \+%Y%m%d%H%M%S\)_(\w+\.sql)" <<'SQL'\n(.*?)^SQL$""", re.MULTILINE | re.DOTALL)
STAMP = "%Y%m%d%H%M%S"
USING = re.compile(r"^using [\w.= ]+;\n", re.MULTILINE)
ORDERS = "-- +migrate Up\ncreate table orders (id integer primary key);\ninsert into orders (id) values (1), (2);\n-- +migrate Down\ndrop table orders;\n"
UNFINISHED = "Results.StatusCode(StatusCodes.Status501NotImplemented)"
CHECKS = """using Larasharp.Framework.Tenancy.Contracts;
using Larasharp.Framework.Testing;
using DemoApp.App.Modules.Orders.Actions;
using DemoApp.Tests.Support.Http;
using Xunit;

namespace DemoApp.Tests.Feature;

public sealed class GuideTests
{
    [Fact]
    public async Task HealthRouteAnswersOnEveryHost()
    {
        await using var app = TestApi.Create();
        var client = await app.StartTestClientAsync(TestApi.Cancellation);
        (await client.GetJsonAsync("/health/ready", TestApi.Cancellation)).AssertOk().AssertJsonPath("status", "ready");
        (await client.ForTenant("acme").GetJsonAsync("/health/ready", TestApi.Cancellation)).AssertOk();
    }

    [Fact]
    public async Task ActionCountsTheOrdersOfTheTenant()
    {
        await using var app = TestApi.Create();
        await using var scope = app.Services.CreateAsyncScope();
        var services = scope.ServiceProvider;
        var count = new CountOrders(services.GetRequiredService<ITenancy>(), services.GetRequiredService<ITenantStore>());
        Assert.Equal(2, await count.InAsync("acme"));
    }
}
"""
NOTES_CHECKS = """using Larasharp.Framework.Testing;
using Shop.Tests.Support.Http;
using Xunit;

namespace Shop.Tests.Feature;

public sealed class CellsGuideTests
{
    [Fact]
    public async Task ANoteNeedsAText()
    {
        await using var app = TestApi.Create();
        var client = (await app.StartTestClientAsync(TestApi.Cancellation)).ForTenant("acme");
        (await client.PostJsonAsync("/notes", null, TestApi.Cancellation)).AssertUnprocessable();
        (await client.PostJsonAsync("/notes?body=hello", null, TestApi.Cancellation)).AssertNoContent();
        (await client.GetJsonAsync("/notes", TestApi.Cancellation)).AssertOk().AssertSee("[\\"hello\\"]");
    }
}
"""


def code_files(text):
    """Return the C# samples with the file that the text before each one names."""
    files = []
    for block in BLOCK.finditer(text):
        if block[1] != "csharp":
            continue
        intro = text[:block.start()].rstrip().rsplit("\n", 1)[-1]
        names = FILE_NAME.findall(intro)
        if len(names) != 1:
            sys.exit(f"The line before a C# sample must name its file: {intro!r}")
        files.append((names[0], block[2]))
    return files


def commands(text):
    """Return the shell lines of the guide in their order."""
    return [line for block in BLOCK.finditer(text) if block[1] == "sh" for line in block[2].splitlines()]


def migrations(text):
    """Return the folder, the name and the SQL of each migration that the guide lets the reader write."""
    return MIGRATION.findall(text)


def next_stamp(folder):
    """Return the current time for the name of a migration, or the second after the last file when that is later."""
    now = datetime.now(timezone.utc).strftime(STAMP)
    last = max((path.name[:14] for path in folder.glob("*.sql")), default="")
    return now if last < now else (datetime.strptime(last, STAMP) + timedelta(seconds=1)).strftime(STAMP)


def merge(existing, sample):
    """Put the usings and the shown part of a sample into the file that the installer wrote."""
    usings = "".join(USING.findall(sample))
    body = USING.sub("", sample).strip("\n")
    if body.endswith(","):
        merged = existing.replace("    ];", f"        {body}\n    ];", 1)
    else:
        signature = re.escape(body.splitlines()[0])
        method = re.compile(rf"^    {signature}\n    {{\n.*?^    }}$", re.MULTILINE | re.DOTALL)
        merged = method.sub(lambda _: "\n".join(f"    {line}" if line else line for line in body.splitlines()), existing, count=1)
    if merged == existing:
        sys.exit(f"The application has no place for this sample:\n{sample}")
    return usings + merged


def write_samples(app_dir, text):
    for name, sample in code_files(text):
        sample = sample.replace(GUIDE_NAME, app_dir.name)
        path = app_dir / name
        if "\nnamespace " not in f"\n{sample}":
            sample = merge(path.read_text(encoding="utf-8"), sample)
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(sample, encoding="utf-8")


def require_not_installed(app_dir, package):
    """Stop when an optional package reached the application without a request."""
    assets = (app_dir / "app/obj/project.assets.json").read_text(encoding="utf-8")
    require(f'"{package}/' not in assets, f"The application must not install {package}.")


def sqlite_settings(app_dir):
    return {"DB_CONNECTION": "sqlite", "DB_DATABASE": str(app_dir / "storage/central.sqlite")}


def run_steps(app_dir, version, env, steps):
    """Run shell lines of a guide with the packages of this check."""
    for step in steps:
        extra = ["--version", version] if step.startswith("dotnet add ") else []
        subprocess.run([*shlex.split(step), *extra], cwd=app_dir, env=env, check=True)


def verify_tenancy_guide(app_dir, version, env):
    """Follow the guide in a new application with SQLite, and run its samples."""
    def run(*command):
        subprocess.run(command, cwd=app_dir, env=env, check=True)

    def console(*arguments):
        run("dotnet", "run", "--project", "app", "--", *arguments)

    text = GUIDE.read_text(encoding="utf-8")
    run("dotnet", "add", "app", "package", "Larasharp.Database.Sqlite", "--version", version)
    env = env | sqlite_settings(app_dir)
    steps = commands(text)
    console("make:controller", "Orders", "ShowOrder")
    write_samples(app_dir, text)
    action = app_dir / "app/Modules/Orders/Actions/ShowOrderAction.cs"
    action.write_text(action.read_text(encoding="utf-8").replace(UNFINISHED, "Results.Ok(new { id })"), encoding="utf-8")
    (app_dir / "tests/Feature/GuideTests.cs").write_text(CHECKS.replace("DemoApp", app_dir.name), encoding="utf-8")
    migration = app_dir / "database/tenant/migrations/sqlite/20260201000000_orders.sql"
    migration.parent.mkdir(parents=True)
    migration.write_text(ORDERS, encoding="utf-8")
    run_steps(app_dir, version, env, steps)
    env["ASPNETCORE_ENVIRONMENT"] = "Development"
    console("contract:generate")
    tested = subprocess.check_output(
        ["dotnet", "run", "--project", "app", "--", "schedule:test", "--name=count-orders"], cwd=app_dir, env=env, text=True)
    if any(f"count-orders for {tenant}" not in tested for tenant in ("acme", "globex")):
        sys.exit(f"The scheduled task of the guide must run in both tenants, got: {tested!r}")
    del env["ASPNETCORE_ENVIRONMENT"]
    run("dotnet", "run", "--project", "tests")
    verify_sql_registration(app_dir, run, version)
    print("The code of docs/tenancy.md builds and runs in a new application.")


def verify_cells_guide(app_dir, version, env):
    """Follow the guide of the cells in the application of the tenancy guide."""
    require_not_installed(app_dir, "Larasharp.Tenancy.Cells")
    text = CELLS_GUIDE.read_text(encoding="utf-8")
    write_samples(app_dir, text)
    steps = commands(text)
    installed = steps.index(CELLS_INSTALL) + 1
    if runs_linux_containers():
        with application_postgres(CELLS_DATABASE):
            settings = env | postgres_settings(CELLS_DATABASE)
            install_cells(app_dir, version, settings, steps[:installed])
            run_cells(app_dir, version, settings, steps[installed:])
    else:
        install_cells(app_dir, version, env | NO_POSTGRES, steps[:installed])
        print(f"Left out, because this system runs no PostgreSQL container: {', '.join(steps[installed:])}, "
              "tenant:create and the refusal of a missing cell.")
    # Without a name, the application serves its tenants as before, also with SQLite.
    subprocess.run(["dotnet", "run", "--project", "tests"], cwd=app_dir, env=env | sqlite_settings(app_dir), check=True)
    print("The code of docs/cells.md builds and runs in the application of docs/tenancy.md.")


def verify_first_cells_guide(app_dir, version, env):
    """Write the application of the guide, build it, and run its migrations and its requests. tools/verify_cells.py runs the cells."""
    text = FIRST_CELLS_GUIDE.read_text(encoding="utf-8")
    settings = env | NO_POSTGRES
    run_steps(app_dir, version, settings, [step for step in commands(text) if step.startswith(("dotnet add app ", "dotnet run --project app "))])
    startup = dict(code_files(GUIDE.read_text(encoding="utf-8")))["bootstrap/Application.cs"]
    path = app_dir / "bootstrap/Application.cs"
    path.write_text(merge(path.read_text(encoding="utf-8"), startup), encoding="utf-8")
    write_samples(app_dir.parent, text)
    (app_dir / "tests/Feature/CellsGuideTests.cs").write_text(NOTES_CHECKS, encoding="utf-8")
    first, second = migrations(text)
    write_migration(app_dir, first)
    if not runs_linux_containers():
        write_migration(app_dir, second)
        require_last_migrations(app_dir, settings, first, second)
        print("Left out, because this system runs no PostgreSQL container: the migrations and the requests of docs/cells-guide.md.")
        return
    with application_postgres(CELLS_DATABASE):
        settings = env | postgres_settings(CELLS_DATABASE)
        run_steps(app_dir, version, settings, ["dotnet run --project app -- migrate", "dotnet run --project app -- tenant:create acme --hostname=acme.example.com"])
        write_migration(app_dir, second)
        require_last_migrations(app_dir, settings, first, second)
        run_steps(app_dir, version, settings, [
            "dotnet run --project app -- tenant:migrate",
            "dotnet run --project tests -- --filter-class Shop.Tests.Feature.CellsGuideTests",
        ])
    print("The code of docs/cells-guide.md builds and runs in a new application.")


def write_migration(app_dir, migration):
    folder, name, sql = migration
    path = app_dir.parent / folder
    (path / f"{next_stamp(path)}_{name}").write_text(sql, encoding="utf-8")


def require_last_migrations(app_dir, env, *expected):
    """A tenant can only move to a version that adds its migrations after all others."""
    subprocess.run(["dotnet", "build", "app"], cwd=app_dir, env=env, check=True)
    described = run_console(app_dir, env, "cell:describe")
    require(described.returncode == 0, f"cell:describe failed: {described.stderr}")
    names = [migration["name"] for migration in json.loads(described.stdout)["migrations"]["tenant"]]
    wanted = [name for _, name, _ in expected]
    require([name[15:] for name in names[-len(wanted):]] == wanted, f"The migrations of the guide must be the last ones, found {names}.")


def run_console(app_dir, env, *arguments):
    command = ["dotnet", "run", "--project", "app", "--no-build", "--", *arguments]
    return subprocess.run(command, cwd=app_dir, env=env, capture_output=True, text=True)


def install_cells(app_dir, version, env, steps):
    """Install the package and describe the application. This needs the settings of PostgreSQL but no server."""
    run_steps(app_dir, version, env, [*steps[:-1], "dotnet run --project app -- tenant:install", steps[-1]])
    described = run_console(app_dir, env, "cell:describe")
    require(described.returncode == 0, f"cell:describe failed: {described.stderr}")
    migrations = json.loads(described.stdout)["migrations"]
    names = [migration["name"] for migration in migrations["central"] + migrations["tenant"]]
    require(sum(name.endswith(("_create_cell_tables.sql", "_create_revoked_tokens.sql")) for name in names) == 2,
            f"cell:describe must list the migrations of the package, found {names}.")


def run_cells(app_dir, version, env, steps):
    """Create the tables and a tenant, and check that a process of a missing cell is refused."""
    run_steps(app_dir, version, env, ["dotnet add app package Larasharp.Cache.Database", *steps, "dotnet run --project app -- tenant:create acme"])
    cell = {
        "APP_INSTANCE": "cell-a",
        "APP_MULTI_SERVER": "true",
        "CACHE_STORE": "database",
        "FILESYSTEM_SHARED": "true",
        "MAINTENANCE_DRIVER": "cache",
        "QUEUE_CONNECTION": "database",
    }
    refused = run_console(app_dir, env | cell, "tenant:run", "acme", "about")
    require(refused.returncode != 0 and "There is no cell 'cell-a'." in refused.stdout + refused.stderr,
            f"A cell that does not exist must be refused, got: {refused.stdout}{refused.stderr}")


def verify_sql_registration(app_dir, run, version):
    """Compile the package author's registration code against installed packages."""
    guide = (ROOT / "docs/modules.md").read_text(encoding="utf-8")
    section = guide.split("### SQL resources", 1)[1].split("\n## ", 1)[0]
    sample, = [code for language, code in BLOCK.findall(section) if language == "csharp"]
    run("dotnet", "add", "app", "package", "Larasharp.Queue.Database", "--version", version)
    source = app_dir / "app/SqlRegistration.cs"
    source.write_text("""using Larasharp.Framework.Database;
using Larasharp.Framework.Queue;
using Microsoft.Extensions.DependencyInjection;

internal sealed class SqlRegistration
{
    internal void Register(IServiceCollection services)
    {
""" + sample + """
    }
}
""", encoding="utf-8")
    try:
        run("dotnet", "build", "app")
    finally:
        source.unlink()
