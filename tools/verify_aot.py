"""Verify IL trimming and NativeAOT compatibility across core Larasharp modules."""

import argparse
from collections import defaultdict
from dataclasses import dataclass
import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile
import time

import aot_starter
from aot_smoke_broadcasting import BROADCAST_SMOKE
from aot_smoke_program import render_program

ROOT = Path(__file__).resolve().parents[1]
PUBLISH_TIMEOUT = 180
RUN_TIMEOUT = 30
SMOKE_MARKER = "AOT_SMOKE_OK"
STARTER_WARNING_LIMITS = {"Trimmed": 254, "NativeAOT": 156}

CORE_MODULES = (
    "Support", "Foundation", "Configuration", "Encryption", "Hashing", "Hashing.Argon2", "Hashing.Bcrypt",
    "Context", "Process", "Pagination", "Authentication", "Authentication.Jwt",
    "Authorization", "Broadcasting", "Broadcasting.Encryption", "Broadcasting.Pusher",
    "Broadcasting.Redis", "Cache", "Database", "Database.Postgres", "Database.Sqlite", "Database.Translation", "Filesystem", "Logging", "Mail", "Mcp", "Notifications.Database", "OAuth",
    "Tenancy", "Tenancy.Cells", "Tenancy.Cells.Control", "Tenancy.Cells.Router",
)

ZERO_WARNING_MODULES = frozenset({
    "Larasharp.Broadcasting", "Larasharp.Broadcasting.Encryption", "Larasharp.Broadcasting.Pusher", "Larasharp.Broadcasting.Redis",
    "Larasharp.Support", "Larasharp.Configuration", "Larasharp.Hashing", "Larasharp.Hashing.Argon2", "Larasharp.Hashing.Bcrypt",
    "Larasharp.Process", "Larasharp.Authentication", "Larasharp.Authentication.Jwt",
    "Larasharp.Database", "Larasharp.Database.Postgres", "Larasharp.Database.Sqlite", "Larasharp.Database.Translation", "Larasharp.Filesystem",
    "Larasharp.Mcp",
    "Larasharp.Notifications.Database",
    "Larasharp.OAuth",
    "Larasharp.Tenancy",
    "Larasharp.Tenancy.Cells",
    "Larasharp.Tenancy.Cells.Control",
    "Larasharp.Tenancy.Cells.Router",
})

KNOWN_WARNING_CEILINGS = {
    "Larasharp.Authorization": 6,
    "Larasharp.Cache": 13,
    "Larasharp.Console": 4,
    "Larasharp.Context": 4,
    "Larasharp.Encryption": 4,
    "Larasharp.Events": 2,
    "Larasharp.Foundation": 4,
    "Larasharp.Http": 24,
    "Larasharp.Logging": 4,
    "Larasharp.OpenApi": 3,
    "Larasharp.Pagination": 4,
    "Larasharp.Queue": 10,
    "Larasharp.Redis": 4,
    "Larasharp.Validation": 37,
}

WARNING_RE = re.compile(
    r"^(?P<prefix>.*?)\b(?:(?:Trim|Aot|AOT)\s+analysis\s+)?warning\s+"
    r"(?P<code>IL[23]\d{3}):\s*(?P<message>.*?)(?:\s+\[(?P<project>[^\]]+)\])?\s*$"
)
LOCATION_RE = re.compile(r"^(?P<path>.+?)\((?P<line>\d+)(?:,\d+)*\)\s*:\s*$")
DETERMINISTIC_PREFIX_RE = re.compile(r"^/_\d*/")
FRAMEWORK_PATH_RE = re.compile(r"(?:^|[\\/])framework[\\/](?P<module>[^\\/]+)[\\/]")
FRAMEWORK_NS_RE = re.compile(r"\bLarasharp\.Framework\.(?P<module>[A-Za-z0-9_]+)\b")


@dataclass(frozen=True)
class AotWarning:
    project: str
    code: str
    location: str
    message: str
    raw: str


def parse_args(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--native-aot", action="store_true", help="Publish with PublishAot=true")
    parser.add_argument("--timeout", type=int, default=PUBLISH_TIMEOUT, help="Publish timeout in seconds")
    return parser.parse_args(argv)


def render_csproj(repo_root=ROOT, modules=CORE_MODULES, native_aot=False):
    root = Path(repo_root).resolve()
    refs = "\n".join(
        f'    <ProjectReference Include="{root / "framework" / module / f"Larasharp.{module}.csproj"}" />'
        for module in modules
    )
    generator = "Foundation.Generators"
    generators = root / "framework" / generator / f"Larasharp.{generator}.csproj"
    refs += f'\n    <ProjectReference Include="{generators}" OutputItemType="Analyzer" ReferenceOutputAssembly="false" />'
    aot_prop = "    <PublishAot>true</PublishAot>\n" if native_aot else ""
    return (
        '<Project Sdk="Microsoft.NET.Sdk">\n'
        "  <PropertyGroup>\n"
        "    <OutputType>Exe</OutputType>\n"
        "    <TargetFramework>net11.0</TargetFramework>\n"
        "    <Nullable>enable</Nullable>\n"
        "    <ImplicitUsings>enable</ImplicitUsings>\n"
        "    <TreatWarningsAsErrors>false</TreatWarningsAsErrors>\n"
        f"{aot_prop}"
        "  </PropertyGroup>\n"
        f"  <ItemGroup>\n{refs}\n  </ItemGroup>\n"
        "</Project>\n"
    )


def normalize_location(prefix, repo_root=ROOT):
    match = LOCATION_RE.match(prefix.strip())
    if not match:
        return prefix.strip().rstrip(":").strip()
    raw_path = match.group("path").replace("\\", "/")
    root_prefix = str(Path(repo_root).resolve()).replace("\\", "/").rstrip("/") + "/"
    rel_path = raw_path[len(root_prefix):] if raw_path.startswith(root_prefix) else raw_path
    rel_path = DETERMINISTIC_PREFIX_RE.sub("", rel_path)
    return f"{rel_path}:{match.group('line')}"


def attribute_project(prefix, message, project_tag):
    if project_tag:
        stem = Path(project_tag.replace("\\", "/")).stem
        if stem.startswith("Larasharp."):
            return stem
    path_match = FRAMEWORK_PATH_RE.search(prefix)
    if path_match:
        return f"Larasharp.{path_match.group('module')}"
    ns_match = FRAMEWORK_NS_RE.search(message)
    return f"Larasharp.{ns_match.group('module')}" if ns_match else None


def parse_warnings(output, repo_root=ROOT):
    grouped = defaultdict(list)
    seen = set()
    third_party = 0

    for line in output.splitlines():
        match = WARNING_RE.match(line.strip())
        if not match:
            continue
        prefix, code, message = match.group("prefix"), match.group("code"), match.group("message").strip()
        project = attribute_project(prefix, message, match.group("project"))
        if project is None:
            third_party += 1
            continue
        location = normalize_location(prefix, repo_root)
        key = (project, location, code)
        if key not in seen:
            seen.add(key)
            grouped[project].append(AotWarning(project, code, location, message, line.strip()))

    return dict(sorted(grouped.items())), third_party


def evaluate_warnings(warnings_by_project, zero_modules=ZERO_WARNING_MODULES, ceilings=KNOWN_WARNING_CEILINGS):
    failures = []
    for project in sorted(warnings_by_project):
        items = warnings_by_project[project]
        ceiling = 0 if project in zero_modules else ceilings.get(project, 0)
        if len(items) > ceiling:
            samples = "\n".join(f"    [{item.code}] {item.location}: {item.message[:140]}" for item in items[:5])
            failures.append(f"{project}: {len(items)} IL2xxx/IL3xxx warning(s) exceeds ceiling {ceiling}\n{samples}")
    return failures


def format_report(warnings_by_project, third_party_count, publish_seconds, run_seconds, native_aot=False):
    mode = "NativeAOT" if native_aot else "Trimmed+Analyzers"
    total = sum(len(items) for items in warnings_by_project.values())
    clean = sorted(m for m in ZERO_WARNING_MODULES if not warnings_by_project.get(m))
    lines = [
        f"AOT/Trim smoke ({mode}): publish {publish_seconds:.2f}s, run {run_seconds:.2f}s, "
        f"{total} Larasharp IL2xxx/IL3xxx warning(s), {third_party_count} third-party warning(s).",
        f"  Zero-warning core modules ({len(clean)}/{len(ZERO_WARNING_MODULES)}): {', '.join(clean)}",
    ]
    for project in sorted(warnings_by_project):
        items = warnings_by_project[project]
        ceiling = 0 if project in ZERO_WARNING_MODULES else KNOWN_WARNING_CEILINGS.get(project, 0)
        codes = ", ".join(sorted({item.code for item in items}))
        lines.append(f"  {project}: {len(items)}/{ceiling} ({codes})")
    return "\n".join(lines)


def build_publish_command(app_csproj, out_dir, scratch, native_aot=False, properties=()):
    command = [
        "dotnet", "publish", str(app_csproj), "-c", "Release", "-o", str(out_dir),
        "-p:TreatWarningsAsErrors=false", "-p:RestorePackagesWithLockFile=false",
        f"-p:NuGetLockFilePath={scratch / 'unused.packages.lock.json'}",
        "-p:UseArtifactsOutput=true", f"-p:ArtifactsPath={scratch / 'artifacts'}", *properties,
    ]
    if not native_aot:
        command.extend([
            "-p:PublishTrimmed=true", "-p:SelfContained=true",
            "-p:EnableTrimAnalyzer=true", "-p:EnableAotAnalyzer=true",
        ])
    return command


def publish_smoke_app(app_csproj, out_dir, scratch, native_aot=False, timeout=PUBLISH_TIMEOUT, properties=()):
    env = os.environ.copy()
    env.update({"DOTNET_CLI_TELEMETRY_OPTOUT": "1", "MSBUILDDISABLENODEREUSE": "1", "DOTNET_CLI_DO_NOT_USE_MSBUILD_SERVER": "1"})
    started = time.monotonic()
    try:
        result = subprocess.run(
            build_publish_command(app_csproj, out_dir, scratch, native_aot=native_aot, properties=properties),
            capture_output=True, text=True, timeout=timeout, env=env,
        )
    except subprocess.TimeoutExpired:
        sys.exit(f"AOT/Trim publish timed out after {timeout}s.")
    output = result.stdout + "\n" + result.stderr
    if result.returncode != 0:
        sys.exit(f"AOT/Trim publish failed (exit {result.returncode}):\n" + "\n".join(output.splitlines()[-40:]))
    return output, time.monotonic() - started


def execute_smoke_binary(out_dir, timeout=RUN_TIMEOUT):
    binary = out_dir / ("AotSmoke.exe" if os.name == "nt" else "AotSmoke")
    if not binary.is_file():
        sys.exit(f"Published smoke binary not found: {binary}")
    started = time.monotonic()
    try:
        result = subprocess.run([str(binary)], capture_output=True, text=True, timeout=timeout)
    except subprocess.TimeoutExpired:
        sys.exit(f"AOT/Trim smoke binary timed out after {timeout}s.")
    if result.returncode != 0:
        sys.exit(f"AOT/Trim smoke binary failed (exit {result.returncode}):\nstdout: {result.stdout}\nstderr: {result.stderr}")
    if SMOKE_MARKER not in result.stdout.splitlines():
        sys.exit(f"AOT/Trim smoke binary did not emit {SMOKE_MARKER!r}; got: {result.stdout!r}")
    return time.monotonic() - started


def verify_starter(scratch, timeout=PUBLISH_TIMEOUT, native_aot=False):
    """The smoke program has no console, so the starter shows that the trimmer keeps every command."""
    # Rebuild shared projects so that an earlier module publish cannot hide their diagnostics.
    scratch = scratch / "starter"
    scratch.mkdir(exist_ok=True)
    mode = "NativeAOT" if native_aot else "Trimmed"
    # The project of the smoke program makes the scratch folder look like the source of an application.
    with tempfile.TemporaryDirectory(prefix="larasharp-starter-", ignore_cleanup_errors=True) as directory:
        out_dir = Path(directory).resolve()
        output, publish_seconds = publish_smoke_app(
            ROOT / aot_starter.PROJECT, out_dir, scratch, timeout=timeout, native_aot=native_aot,
            properties=aot_starter.publish_properties(ROOT, scratch, native_aot))
        warnings = [line for line in output.splitlines() if WARNING_RE.match(line.strip())]
        limit = STARTER_WARNING_LIMITS[mode]
        if len(warnings) > limit:
            sys.exit(f"{mode} starter: {len(warnings)} IL warnings exceed limit {limit}.\n" + "\n".join(warnings))
        run_seconds = aot_starter.run_commands(out_dir)
        aot_starter.check_request(out_dir)
    return f"{mode} starter: {len(warnings)}/{limit} IL warnings, /missing passed, publish {publish_seconds:.2f}s, {len(aot_starter.COMMANDS)} commands {run_seconds:.2f}s."


def main(argv=None):
    args = parse_args(argv)
    with tempfile.TemporaryDirectory(prefix="larasharp-aot-", ignore_cleanup_errors=True) as directory:
        scratch = Path(directory).resolve()
        app_dir, out_dir = scratch / "app", scratch / "out"
        app_dir.mkdir()
        app_csproj = app_dir / "AotSmoke.csproj"
        app_csproj.write_text(render_csproj(ROOT, native_aot=args.native_aot), encoding="utf-8")
        (app_dir / "Program.cs").write_text(render_program(), encoding="utf-8")
        (app_dir / "BroadcastSmoke.cs").write_text(BROADCAST_SMOKE, encoding="utf-8")
        output, publish_seconds = publish_smoke_app(app_csproj, out_dir, scratch, native_aot=args.native_aot, timeout=args.timeout)
        warnings_by_project, third_party_count = parse_warnings(output, ROOT)
        run_seconds = execute_smoke_binary(out_dir)
        starter = verify_starter(scratch, args.timeout, args.native_aot)

    print(format_report(warnings_by_project, third_party_count, publish_seconds, run_seconds, args.native_aot))
    print(starter)
    failures = evaluate_warnings(warnings_by_project)
    if failures:
        sys.exit("AOT/Trim warning regressions detected:\n" + "\n".join(failures))


if __name__ == "__main__":
    main()
