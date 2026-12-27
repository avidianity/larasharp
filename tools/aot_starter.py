"""Publish the starter application trimmed and run commands in it."""

import shutil
import subprocess
import sys
import time

PROJECT = "app/Larasharp.App.csproj"
RUN_TIMEOUT = 30
MIGRATION = "20260101000000_smoke.sql"

# A package outside the framework: its commands come from the container, those of the framework do not.
PACKAGE = "OAuth"

# One command for each way in which a command is created, with a text that its output contains.
COMMANDS = (
    (("list",), "oauth:keys"),
    (("key:generate",), "Application key set"),
    (("migrate",), MIGRATION),
    (("queue:failed",), "No failed-job store is configured."),
    (("oauth:keys",), "OAuth signing key written"),
)

DATABASE = "DB_CONNECTION=sqlite\nDB_DATABASE=smoke.sqlite\n"


def write_package_targets(repo_root, scratch):
    """Returns a file that installs the package in the starter without changing its project."""
    project = repo_root / "framework" / PACKAGE / f"Larasharp.{PACKAGE}.csproj"
    targets = scratch / "package.targets"
    targets.write_text(
        "<Project>\n"
        "  <ItemGroup Condition=\"'$(MSBuildProjectName)' == 'Larasharp.App'\">\n"
        f'    <ProjectReference Include="{project}" />\n'
        "  </ItemGroup>\n"
        "</Project>\n",
        encoding="utf-8")
    return targets


def publish_properties(repo_root, scratch):
    return ["-p:UseAppHost=true", f"-p:CustomAfterMicrosoftCommonTargets={write_package_targets(repo_root, scratch)}"]


def prepare(out_dir):
    """Writes the settings of the starter for SQLite and one migration, and returns the program to run."""
    published = out_dir / "Larasharp.App"
    if not published.is_file():
        sys.exit(f"Published starter not found: {published}")
    # macOS takes a program whose name ends in .App for an application bundle and kills it.
    binary = out_dir / "starter"
    shutil.copy2(published, binary)
    environment = out_dir / ".env"
    example = (out_dir / ".env.example").read_text(encoding="utf-8").splitlines()
    environment.write_text("\n".join(line for line in example if not line.startswith("DB_")) + "\n" + DATABASE, encoding="utf-8")
    environment.chmod(0o600)
    migrations = out_dir / "database" / "migrations" / "sqlite"
    migrations.mkdir(parents=True, exist_ok=True)
    (migrations / MIGRATION).write_text("create table smoke (id integer primary key);\n", encoding="utf-8")
    return binary


def run_commands(out_dir, timeout=RUN_TIMEOUT):
    binary = prepare(out_dir)
    started = time.monotonic()
    for arguments, expected in COMMANDS:
        name = " ".join(arguments)
        try:
            result = subprocess.run([str(binary), *arguments], cwd=out_dir, capture_output=True, text=True, timeout=timeout)
        except subprocess.TimeoutExpired:
            sys.exit(f"Trimmed starter: '{name}' timed out after {timeout}s.")
        if result.returncode != 0 or expected not in result.stdout:
            sys.exit(
                f"Trimmed starter: '{name}' failed (exit {result.returncode}), expected {expected!r}:\n"
                f"stdout: {result.stdout}\nstderr: {result.stderr}")
    return time.monotonic() - started
