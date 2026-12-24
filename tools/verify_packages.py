"""Pack all Larasharp NuGet packages and run an end-to-end installer smoke test."""

import argparse
import os
from pathlib import Path
import sqlite3
import subprocess
import sys
import tempfile
import xml.etree.ElementTree as ET
import zipfile

from verify_guide import verify_tenancy_guide

ROOT = Path(__file__).resolve().parents[1]
INSTALLER_ID = "Larasharp.Installer"


def parse_args(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--version", default="0.4.0", help="Package version to pack and test")
    parser.add_argument("--output", type=Path, help="Optional directory to keep packed .nupkg/.snupkg files")
    parser.add_argument("--skip-e2e", action="store_true", help="Only pack and validate package metadata")
    return parser.parse_args(argv)


def expected_library_packages():
    packages = []
    for project in sorted((ROOT / "framework").glob("*/*.csproj")):
        packages.append(project.stem)
    return packages


def run(command, cwd=ROOT, env=None):
    subprocess.run(command, cwd=cwd, env=env, check=True)


def require(condition, message):
    if not condition:
        sys.exit(message)


def validate_nuspec(path, names, nuspec_bytes):
    root = ET.fromstring(nuspec_bytes)
    ns = {"n": root.tag.split("}")[0].strip("{")} if "}" in root.tag else {}
    prefix = "n:" if ns else ""
    metadata = root.find(f"{prefix}metadata", ns)
    require(metadata is not None, f"Missing metadata in {path.name}.")
    license_node = metadata.find(f"{prefix}license", ns)
    readme_node = metadata.find(f"{prefix}readme", ns)
    repo_node = metadata.find(f"{prefix}repository", ns)
    require(license_node is not None and license_node.text == "MIT", f"Invalid license in {path.name}.")
    require(readme_node is not None and readme_node.text == "README.md" and "README.md" in names,
            f"Missing README.md in {path.name}.")
    require(repo_node is not None and "avidianity/larasharp" in repo_node.attrib.get("url", ""),
            f"Missing repository metadata in {path.name}.")


def validate_nupkg(path, require_symbols):
    with zipfile.ZipFile(path) as archive:
        names = set(archive.namelist())
        nuspecs = [name for name in names if name.endswith(".nuspec")]
        if len(nuspecs) != 1:
            sys.exit(f"Expected 1 nuspec in {path.name}, found {len(nuspecs)}.")
        validate_nuspec(path, names, archive.read(nuspecs[0]))
    if require_symbols and not path.with_suffix(".snupkg").is_file():
        sys.exit(f"Missing symbol package {path.with_suffix('.snupkg').name}.")


def pack_all(feed, version):
    run([
        "dotnet", "pack", "Larasharp.slnx", "-c", "Release", "--no-restore",
        "-o", str(feed), f"-p:Version={version}",
    ])
    libraries = expected_library_packages()
    for pkg in libraries:
        nupkg = feed / f"{pkg}.{version}.nupkg"
        if not nupkg.is_file():
            sys.exit(f"Missing packed library package {nupkg.name}.")
        validate_nupkg(nupkg, require_symbols=True)

    installer_pkg = feed / f"{INSTALLER_ID}.{version}.nupkg"
    if not installer_pkg.is_file():
        sys.exit(f"Missing installer tool package {installer_pkg.name}.")
    validate_nupkg(installer_pkg, require_symbols=False)
    print(f"Packed and validated {len(libraries)} library packages + {INSTALLER_ID} ({version}).")


def run_installer_e2e(feed, version, scratch):
    tools_dir = scratch / "tools"
    workspace = scratch / "workspace"
    workspace.mkdir()
    nuget_cache = scratch / "nuget-cache"
    env = os.environ.copy()
    env["NUGET_PACKAGES"] = str(nuget_cache)
    env["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1"
    env["MSBUILDDISABLENODEREUSE"] = "1"
    env["DOTNET_CLI_DO_NOT_USE_MSBUILD_SERVER"] = "1"

    run([
        "dotnet", "tool", "install", INSTALLER_ID,
        "--version", version,
        "--add-source", str(feed),
        "--tool-path", str(tools_dir),
    ], env=env)

    binary = tools_dir / ("larasharp.exe" if os.name == "nt" else "larasharp")
    run([str(binary), "--version"], cwd=workspace, env=env)

    def install(folder):
        run([
            str(binary), "new", "DemoApp",
            "--source", str(feed),
            "--framework-version", version,
            "--no-interaction",
        ], cwd=folder, env=env)
        return folder / "DemoApp"

    app_dir = install(workspace)
    guide = scratch / "guide"
    guide.mkdir()
    verify_tenancy_guide(install(guide), version, env)

    run(["dotnet", "build", "--no-restore"], cwd=app_dir, env=env)
    about = subprocess.check_output(
        ["dotnet", "run", "--project", "app", "--no-build", "--", "about"],
        cwd=app_dir, env=env, text=True,
    )
    if "DemoApp" not in about:
        sys.exit(f"Expected DemoApp in about output, got: {about!r}")

    run(["dotnet", "run", "--project", "app", "--no-build", "--", "contract:check"], cwd=app_dir, env=env)
    run(["dotnet", "run", "--project", "tests", "--no-build"], cwd=app_dir, env=env)
    run(["dotnet", "run", "--project", "app", "--no-build", "--", "make:controller", "Billing", "ReadInvoice"],
        cwd=app_dir, env=env)
    run(["dotnet", "run", "--project", "app", "--no-build", "--", "make:migration", "create_invoices"],
        cwd=app_dir, env=env)
    run(["dotnet", "run", "--project", "app", "--no-build", "--", "make:seeder", "Invoice"],
        cwd=app_dir, env=env)
    run(["dotnet", "run", "--project", "app", "--no-build", "--", "make:test", "Invoice", "--unit"],
        cwd=app_dir, env=env)
    run(["dotnet", "add", "app", "package", "Larasharp.Mcp", "--version", version], cwd=app_dir, env=env)
    for primitive in ("tool", "resource", "prompt"):
        run(["dotnet", "run", "--project", "app", "--no-build", "--", f"make:mcp-{primitive}", "Billing", "FindInvoice"],
            cwd=app_dir, env=env)
    run(["dotnet", "run", "--project", "app", "--no-build", "--", "config:publish", "broadcasting"],
        cwd=app_dir, env=env)
    run(["dotnet", "run", "--project", "app", "--no-build", "--", "lang:publish"],
        cwd=app_dir, env=env)

    migrations = list((app_dir / "database/migrations/pgsql").glob("*_create_invoices.sql"))
    require(len(migrations) == 1, "make:migration did not create create_invoices migration.")
    require((app_dir / "database/migrations/pgsql/20260101000000_history.sql").is_file(), "Missing starter history migration.")
    require((app_dir / "database/seeders/DatabaseSeeder.cs").is_file(), "Missing starter DatabaseSeeder.")
    require((app_dir / "database/seeders/InvoiceSeeder.cs").is_file(), "make:seeder did not create InvoiceSeeder.")
    require(not (app_dir / "database/queries").exists(), "Starter should not contain internal database/queries.")
    require((app_dir / "config/DatabaseConfig.cs").is_file(), "Missing starter config/DatabaseConfig.cs.")
    require((app_dir / "config/BroadcastingConfig.cs").is_file(), "config:publish did not create BroadcastingConfig.cs.")
    require((app_dir / "lang/en/http.json").is_file(), "lang:publish did not publish lang/en/http.json.")
    require((app_dir / "storage/logs/.gitignore").is_file(), "Missing storage/logs/.gitignore.")
    require((app_dir / "tests/Unit/ExampleUnitTests.cs").is_file(), "Missing tests/Unit/ExampleUnitTests.cs.")
    require((app_dir / "tests/Unit/InvoiceTests.cs").is_file(), "make:test --unit did not create InvoiceTests.cs.")

    controller = app_dir / "app/Modules/Billing/Http/Controllers/ReadInvoiceController.cs"
    if "namespace DemoApp.App.Modules.Billing.Http.Controllers;" not in controller.read_text(encoding="utf-8"):
        sys.exit("Generated controller did not use DemoApp.App namespace.")

    run(["dotnet", "build", "--no-restore"], cwd=app_dir, env=env)
    run(["dotnet", "run", "--project", "app", "--no-build", "--", "contract:generate"], cwd=app_dir, env=env)
    run(["dotnet", "run", "--project", "app", "--no-build", "--", "contract:check"], cwd=app_dir, env=env)
    run(["dotnet", "run", "--project", "tests", "--no-build"], cwd=app_dir, env=env)
    verify_sql_translation_tool(app_dir, version, env)
    print("Installer end-to-end smoke test passed (DemoApp build, about, contract:check, make:controller, sql-translate, tests).")


def verify_sql_translation_tool(app_dir, version, env):
    packages_props = app_dir / "Directory.Packages.props"
    props_text = packages_props.read_text(encoding="utf-8")
    props_text = props_text.replace(
        "</ItemGroup>",
        f'    <PackageVersion Include="Larasharp.Database.Translation" Version="{version}" />\n  </ItemGroup>',
        1,
    )
    packages_props.write_text(props_text, encoding="utf-8")

    invoice_migration = next((app_dir / "database/migrations/pgsql").glob("*_create_invoices.sql"))
    invoice_migration.write_text(
        "-- +migrate Up\ncreate table invoices (id bigint generated by default as identity primary key, number text collate \"C\" not null);\n"
        "-- +migrate Down\ndrop table if exists invoices;\n",
        encoding="utf-8",
    )

    tool_dir = app_dir / "tools" / "SqlTranslate"
    tool_dir.mkdir(parents=True, exist_ok=True)
    (tool_dir / "SqlTranslate.csproj").write_text(
        '<Project Sdk="Microsoft.NET.Sdk">\n'
        '  <PropertyGroup>\n'
        '    <OutputType>Exe</OutputType>\n'
        '    <TargetFramework>net11.0</TargetFramework>\n'
        '    <Nullable>enable</Nullable>\n'
        '    <ImplicitUsings>enable</ImplicitUsings>\n'
        '    <RestorePackagesWithLockFile>false</RestorePackagesWithLockFile>\n'
        '  </PropertyGroup>\n'
        '  <ItemGroup>\n'
        '    <PackageReference Include="Larasharp.Database.Translation" />\n'
        '  </ItemGroup>\n'
        '</Project>\n',
        encoding="utf-8",
    )
    (tool_dir / "Program.cs").write_text(
        'using Larasharp.Framework.Database;\n'
        'using Larasharp.Framework.Database.Targets;\n\n'
        'return await SqlTranslation.RunAsync(args, options =>\n'
        '{\n'
        '    options.AddTarget(new SqliteTranslationTarget());\n'
        '    options.SkipFile("sqlite", "20260101000000_history.sql", "audit triggers and partitions exist only in PostgreSQL");\n'
        '    options.SkipFile("sqlite", "20260101000001_jobs.sql", "framework.jobs uses a PostgreSQL schema");\n'
        '    options.SkipFile("sqlite", "20261222000000_jobs_ready_index.sql", "framework.jobs uses a PostgreSQL schema");\n'
        '}).ConfigureAwait(false);\n',
        encoding="utf-8",
    )

    run(["dotnet", "run", "--project", "tools/SqlTranslate"], cwd=app_dir, env=env)
    run(["dotnet", "run", "--project", "tools/SqlTranslate", "--", "--check"], cwd=app_dir, env=env)
    sqlite_migration = app_dir / "database/migrations/sqlite" / invoice_migration.name
    require(sqlite_migration.is_file(), "SqlTranslate tool did not generate SQLite invoice migration.")

    sqlite_db = app_dir / "storage" / "test.sqlite"
    sqlite_sql = sqlite_migration.read_text(encoding="utf-8")
    up_sql = sqlite_sql.split("-- +migrate Down", 1)[0]
    with sqlite3.connect(sqlite_db) as conn:
        conn.executescript(up_sql)
        tables = [row[0] for row in conn.execute("SELECT name FROM sqlite_master WHERE type = 'table'")]
    require("invoices" in tables, f"SQLite migration did not create invoices table; found: {tables}")

    publish_out = app_dir / "publish-out"
    run(["dotnet", "restore", "app", "--locked-mode"], cwd=app_dir, env=env)
    run(["dotnet", "publish", "app", "--no-restore", "-c", "Release", "-o", str(publish_out), "-p:Version=0.0.0"],
        cwd=app_dir, env=env)
    leaked = [
        p.name for p in publish_out.rglob("*")
        if "pgsqlparser" in p.name.lower() or "database.translation" in p.name.lower()
    ]
    require(not leaked, f"Published app unexpectedly contained translation artifacts: {leaked}")


def main(argv=None):
    args = parse_args(argv)
    os.chdir(ROOT)
    with tempfile.TemporaryDirectory(prefix="larasharp-pack-", ignore_cleanup_errors=True) as directory:
        scratch = Path(directory).resolve()
        feed = args.output.resolve() if args.output else scratch / "feed"
        feed.mkdir(parents=True, exist_ok=True)
        pack_all(feed, args.version)
        if not args.skip_e2e:
            run_installer_e2e(feed, args.version, scratch)


if __name__ == "__main__":
    main()
