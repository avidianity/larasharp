"""Build and run the code of docs/tenancy.md in a freshly installed application."""

from pathlib import Path
import re
import shlex
import subprocess
import sys

ROOT = Path(__file__).resolve().parents[1]
GUIDE = ROOT / "docs/tenancy.md"
GUIDE_NAME = "MyApp"
BLOCK = re.compile(r"^```(\w+)\n(.*?)^```$", re.MULTILINE | re.DOTALL)
FILE_NAME = re.compile(r"`([\w/]+\.cs)`")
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
        if "\nnamespace " not in sample:
            sample = merge(path.read_text(encoding="utf-8"), sample)
        path.parent.mkdir(parents=True, exist_ok=True)
        path.write_text(sample, encoding="utf-8")


def verify_tenancy_guide(app_dir, version, env):
    """Follow the guide in a new application with SQLite, and run its samples."""
    def run(*command):
        subprocess.run(command, cwd=app_dir, env=env, check=True)

    def console(*arguments):
        run("dotnet", "run", "--project", "app", "--", *arguments)

    text = GUIDE.read_text(encoding="utf-8")
    env = env | {"DB_CONNECTION": "sqlite", "DB_DATABASE": str(app_dir / "storage/central.sqlite")}
    steps = commands(text)
    console("make:controller", "Orders", "ShowOrder")
    write_samples(app_dir, text)
    action = app_dir / "app/Modules/Orders/Actions/ShowOrderAction.cs"
    action.write_text(action.read_text(encoding="utf-8").replace(UNFINISHED, "Results.Ok(new { id })"), encoding="utf-8")
    (app_dir / "tests/Feature/GuideTests.cs").write_text(CHECKS.replace("DemoApp", app_dir.name), encoding="utf-8")
    migration = app_dir / "database/tenant/migrations/sqlite/20260201000000_orders.sql"
    migration.parent.mkdir(parents=True)
    migration.write_text(ORDERS, encoding="utf-8")
    for step in steps:
        extra = ["--version", version] if step.startswith("dotnet add ") else []
        run(*shlex.split(step), *extra)
    env["ASPNETCORE_ENVIRONMENT"] = "Development"
    console("contract:generate")
    tested = subprocess.check_output(
        ["dotnet", "run", "--project", "app", "--", "schedule:test", "--name=count-orders"], cwd=app_dir, env=env, text=True)
    if any(f"count-orders for {tenant}" not in tested for tenant in ("acme", "globex")):
        sys.exit(f"The scheduled task of the guide must run in both tenants, got: {tested!r}")
    del env["ASPNETCORE_ENVIRONMENT"]
    run("dotnet", "run", "--project", "tests")
    print("The code of docs/tenancy.md builds and runs in a new application.")
