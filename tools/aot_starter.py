"""Exercise commands and an HTTP request in the trimmed or native starter."""

import json
import os
import socket
import subprocess
import sys
import time
import urllib.error
import urllib.request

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
    (("about",), "Larasharp"),
    (("probe:starter",), "Starter command ran"),
    (("queue:failed",), "No failed jobs found."),
    (("oauth:keys",), "OAuth signing key written"),
)

DATABASE = "DB_CONNECTION=sqlite\nDB_DATABASE=smoke.sqlite\n"


def write_package_targets(repo_root, scratch):
    """Returns a file that installs the package in the starter without changing its project."""
    project = repo_root / "framework" / PACKAGE / f"Larasharp.{PACKAGE}.csproj"
    command = scratch / "StarterCommand.cs"
    command.write_text("""using Larasharp.Framework.Console;
using Larasharp.Framework.Console.Contracts;

namespace Larasharp.App.Console.Commands;

[CommandSignature("probe:starter", "Run an application command.")]
internal sealed class StarterCommand : ICommand
{
    public Task HandleAsync(Arguments arguments, TextWriter output, CancellationToken cancellationToken) =>
        output.WriteLineAsync("Starter command ran");
}
""", encoding="utf-8")
    targets = scratch / "package.targets"
    targets.write_text(
        "<Project>\n"
        "  <ItemGroup Condition=\"'$(MSBuildProjectName)' == 'Larasharp.App'\">\n"
        f'    <Compile Include="{command}" />\n'
        f'    <ProjectReference Include="{project}" />\n'
        "  </ItemGroup>\n"
        "</Project>\n",
        encoding="utf-8")
    return targets


def publish_properties(repo_root, scratch, native_aot=False):
    properties = ["-p:UseAppHost=true", f"-p:CustomAfterMicrosoftCommonTargets={write_package_targets(repo_root, scratch)}"]

    if native_aot:
        # A global PublishAot property would also target the netstandard source generators.
        props = scratch / "starter.props"
        props.write_text(
            """<Project><PropertyGroup Condition="'$(MSBuildProjectName)' == 'Larasharp.App'">
  <PublishAot>true</PublishAot>
</PropertyGroup></Project>""", encoding="utf-8")
        properties.append(f"-p:CustomBeforeMicrosoftCommonProps={props}")
    return properties


def executable(out_dir):
    return out_dir / ("Larasharp.Host.exe" if os.name == "nt" else "Larasharp.Host")


def prepare(out_dir):
    """Writes the settings of the starter for SQLite and one migration, and returns the program to run."""
    binary = executable(out_dir)
    if not binary.is_file():
        sys.exit(f"Published starter not found: {binary}")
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
            sys.exit(f"Published starter: '{name}' timed out after {timeout}s.")
        if result.returncode != 0 or expected not in result.stdout:
            sys.exit(
                f"Published starter: '{name}' failed (exit {result.returncode}), expected {expected!r}:\n"
                f"stdout: {result.stdout}\nstderr: {result.stderr}")
    return time.monotonic() - started


def check_request(out_dir, timeout=RUN_TIMEOUT):
    """Check the same structured 404 as the generated starter test."""
    with socket.socket() as listener:
        listener.bind(("127.0.0.1", 0))
        url = f"http://127.0.0.1:{listener.getsockname()[1]}"
    env = os.environ | {"OAUTH_ISSUER": "https://issuer.example", "OAUTH_CONSENT_URL": "https://issuer.example/consent"}
    with subprocess.Popen([str(executable(out_dir)), "serve", f"--urls={url}"], cwd=out_dir, env=env) as server:
        try:
            deadline = time.monotonic() + timeout
            while time.monotonic() < deadline:
                if server.poll() is not None:
                    sys.exit(f"Published starter exited before /missing (exit {server.returncode}).")
                try:
                    with urllib.request.urlopen(url + "/missing", timeout=2):
                        sys.exit("The starter accepted an unknown route.")
                except urllib.error.HTTPError as error:
                    with error:
                        if error.code == 404 and json.load(error).get("code") == "not_found":
                            return
                        sys.exit(f"Published starter /missing failed: {error}")
                except OSError:
                    time.sleep(0.2)
            sys.exit(f"Published starter did not answer /missing within {timeout}s.")
        finally:
            if server.poll() is None:
                server.terminate()
                try:
                    server.wait(timeout=5)
                except subprocess.TimeoutExpired:
                    server.kill()
