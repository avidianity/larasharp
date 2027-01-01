"""Pack all Larasharp NuGet packages and run an end-to-end installer smoke test."""

import argparse
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import xml.etree.ElementTree as ET
import zipfile

from process import require, run
from sql_translation_app import verify_translated_application
from verify_starter_drivers import verify_starters
from verify_guide import require_not_installed, verify_cells_guide, verify_first_cells_guide, verify_tenancy_guide

ROOT = Path(__file__).resolve().parents[1]
INSTALLER_ID = "Larasharp.Installer"
INSTALLER_PROJECT = ROOT / "installer" / "Larasharp.Installer.csproj"


def default_version(project=INSTALLER_PROJECT):
    root = ET.parse(project).getroot()
    node = root.find("./PropertyGroup/VersionPrefix")
    require(node is not None and bool(node.text and node.text.strip()),
            f"Missing <VersionPrefix> in {project}.")
    return node.text.strip()


def parse_args(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--version", default=default_version(), help="Package version to pack and test")
    parser.add_argument("--output", type=Path, help="Optional directory to keep packed .nupkg/.snupkg files")
    parser.add_argument("--skip-e2e", action="store_true", help="Only pack and validate package metadata")
    return parser.parse_args(argv)


def expected_library_packages():
    packages = []
    for project in sorted((ROOT / "framework").glob("*/*.csproj")):
        packages.append(project.stem)
    return packages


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
    ], cwd=ROOT)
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

# The same version can already be on nuget.org, so the applications of this check take our packages only from its own feed.
OWN_PACKAGES = """<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSourceMapping>
    <packageSource key="larasharp-local">
      <package pattern="Larasharp.*" />
    </packageSource>
    <packageSource key="nuget.org">
      <package pattern="*" />
    </packageSource>
  </packageSourceMapping>
</configuration>
"""


class Installer:
    """The installer from the packed packages. Everything that it creates takes our packages only from the feed."""

    def __init__(self, feed, version, scratch):
        self.version = version
        self._feed = feed
        (scratch / "nuget.config").write_text(OWN_PACKAGES, encoding="utf-8")
        self.env = os.environ | {
            "NUGET_PACKAGES": str(scratch / "nuget-cache"),
            "DOTNET_CLI_TELEMETRY_OPTOUT": "1",
            "MSBUILDDISABLENODEREUSE": "1",
            "DOTNET_CLI_DO_NOT_USE_MSBUILD_SERVER": "1",
        }
        run([
            "dotnet", "tool", "install", INSTALLER_ID,
            "--version", version,
            "--source", str(feed),
            "--tool-path", str(scratch / "tools"),
        ], cwd=ROOT, env=self.env)
        self._binary = scratch / "tools" / ("larasharp.exe" if os.name == "nt" else "larasharp")
        run([str(self._binary), "--version"], cwd=scratch, env=self.env)

    def create(self, name, folder, *options):
        """Create a new application in the folder, and return its path."""
        run([
            str(self._binary), "new", name,
            "--source", str(self._feed),
            "--framework-version", self.version,
            "--no-interaction", *options,
        ], cwd=folder, env=self.env)
        return folder / name


def verify_settings(app_dir, env):
    command = ["dotnet", "run", "--project", "app", "--no-build", "--"]

    def execute(*args, variables=env):
        return subprocess.check_output([*command, *args], cwd=app_dir, env=variables, text=True, timeout=90)

    execute("key:generate", "--force")
    original = (app_dir / ".env").read_bytes()
    require("APP_KEY=***" in execute("config:show", "app"), "config:show did not mask APP_KEY.")
    encrypted = execute("env:encrypt", "--prune")
    key = next(line.removeprefix("Key: ") for line in encrypted.splitlines() if line.startswith("Key: "))
    execute("env:decrypt", variables=env | {"LARASHARP_ENV_ENCRYPTION_KEY": key})
    require((app_dir / ".env").read_bytes() == original, "The environment file did not round trip.")
    execute("queue:work", "--once", "--sleep=0")


def run_installer_e2e(feed, version, scratch):
    workspace = scratch / "workspace"
    workspace.mkdir()
    installer = Installer(feed, version, scratch)
    env = installer.env
    verify_starters(installer, scratch)

    app_dir = installer.create("DemoApp", workspace)
    guide = scratch / "guide"
    guide.mkdir()
    guide_app = installer.create("DemoApp", guide)
    verify_tenancy_guide(guide_app, version, env)
    verify_cells_guide(guide_app, version, env)
    verify_first_cells_guide(installer.create("Shop", guide), version, env)

    run(["dotnet", "build", "--no-restore"], cwd=app_dir, env=env)
    verify_settings(app_dir, env)
    for optional in ("Larasharp.Tenancy", "Larasharp.Tenancy.Cells", "Larasharp.Tenancy.Cells.Control", "Larasharp.Tenancy.Cells.Router"):
        require_not_installed(app_dir, optional)
    about = subprocess.check_output(
        ["dotnet", "run", "--project", "app", "--no-build", "--", "about"],
        cwd=app_dir, env=env, text=True,
    )
    if "DemoApp" not in about:
        sys.exit(f"Expected DemoApp in about output, got: {about!r}")

    run(["dotnet", "run", "--project", "app", "--no-build", "--", "contract:check"], cwd=app_dir, env=env)
    run(["dotnet", "run", "--project", "tests", "--no-build"], cwd=app_dir, env=env)
    verify_testing_runner(app_dir, env)
    run(["dotnet", "run", "--project", "app", "--no-build", "--", "make:controller", "Billing", "ReadInvoice"],
        cwd=app_dir, env=env)
    run(["dotnet", "run", "--project", "app", "--no-build", "--", "make:migration", "create_products"],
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

    migrations = list((app_dir / "database/migrations/pgsql").glob("*_create_products.sql"))
    require(len(migrations) == 1, "make:migration did not create the create_products migration.")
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
    verify_translated_application(app_dir, version, env)
    verify_publish_without_translator(app_dir, env)
    print("Installer end-to-end smoke test passed (DemoApp build, about, contract:check, make:controller, sql-translate, tests).")


def verify_testing_runner(app_dir, env):
    require(not list(app_dir.rglob("*.py")), "Scaffolded application unexpectedly shipped Python files.")
    require(".larasharp/" in (app_dir / ".gitignore").read_text(encoding="utf-8"), "Missing .larasharp/ in .gitignore.")
    require("Microsoft.Testing.Platform" in (app_dir / "global.json").read_text(encoding="utf-8"), "Missing MTP runner in global.json.")
    require("--affected" in (app_dir / "README.md").read_text(encoding="utf-8"), "Missing --affected in starter README.md.")
    require((app_dir / ".larasharp/tia/tia.db").is_file(), "Cold test run did not populate .larasharp/tia/tia.db.")

    local_env = {
        key: value for key, value in env.items()
        if key not in ("CI", "GITHUB_ACTIONS", "TF_BUILD", "GITLAB_CI", "BUILDKITE", "CIRCLECI", "JENKINS_URL")
    }
    affected = subprocess.check_output(
        ["dotnet", "run", "--project", "tests", "--no-build", "--", "--affected"],
        cwd=app_dir, env=local_env, text=True, timeout=120,
    )
    require("Larasharp TIA: executed 0, replayed 4 passed, total 4" in affected, f"Expected cached TIA replay, got:\n{affected}")

    unit_test = app_dir / "tests/Unit/ExampleUnitTests.cs"
    original_unit = unit_test.read_text(encoding="utf-8")
    try:
        unit_test.write_text(original_unit + "// trigger single-file TIA edit\n", encoding="utf-8")
        run(["dotnet", "build", "--no-restore"], cwd=app_dir, env=env)
        shard_one = subprocess.check_output(
            ["dotnet", "test", "--no-build", "--output", "Detailed", "--", "--affected", "--shard", "1/2", "--tia-allow-ci"],
            cwd=app_dir, env=env, text=True, timeout=120,
        )
        require("Larasharp TIA: executed 1, replayed 3 passed, total 4" in shard_one, f"Expected 1 affected test, got:\n{shard_one}")
        require("Larasharp shard 1/2: 1/1 unit(s), 1 class(es), 1 test case(s)" in shard_one, f"Expected shard 1/2 assignment, got:\n{shard_one}")

        shard_two = subprocess.check_output(
            ["dotnet", "test", "--no-build", "--output", "Detailed", "--", "--affected", "--shard", "2/2", "--tia-allow-ci", "--ignore-exit-code", "8"],
            cwd=app_dir, env=env, text=True, timeout=120,
        )
        require("Larasharp shard 2/2: 0/1 unit(s), 0 class(es), 0 test case(s)" in shard_two, f"Expected empty shard 2/2, got:\n{shard_two}")
    finally:
        unit_test.write_text(original_unit, encoding="utf-8")


def verify_publish_without_translator(app_dir, env):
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
