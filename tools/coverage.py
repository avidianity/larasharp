"""Measure the full application, framework, and installer suite, excluding SDK-generated files."""

from collections import defaultdict
from pathlib import Path
import json
import os
import shutil
import subprocess
import sys
import tempfile

from process import exit_on_stop_signals, run_stoppable

ROOT = Path(__file__).resolve().parents[1]
TEST_ASSEMBLIES = (
    ("tests/Architecture/bin/Debug/net11.0/Larasharp.Tests.Architecture.dll", False),
    ("tests/Unit/bin/Debug/net11.0/Larasharp.Tests.Unit.dll", False),
    ("tests/Feature/bin/Debug/net11.0/Larasharp.Tests.Feature.dll", False),
    ("tests/Integration/bin/Debug/net11.0/Larasharp.Tests.Integration.dll", True),
)


def coverlet_command(assembly, report, dotnet, merge=False, use_services=False):
    command = [
        "dotnet", "tool", "run", "coverlet", "--", assembly,
        "--target", dotnet, "--targetargs", assembly,
        "--include", "[Larasharp.*]*", "--exclude", "[Larasharp.Tests.*]*",
        "--exclude-by-file", "**/obj/**",
        "--format", "json", "--output", str(report),
    ]
    if merge:
        command.extend(["--merge-with", str(report)])
    if use_services:
        return [sys.executable, "-B", "tools/services.py", *command]
    return command


def collect(folder):
    subprocess.run(["dotnet", "tool", "restore"], check=True)
    subprocess.run(["dotnet", "build", "-p:RestoreLockedMode=true", "-p:ContinuousIntegrationBuild=false"], check=True)
    # Per-line Cobertura summaries can omit branches that share a source location.
    report = folder / "coverage.json"
    dotnet = shutil.which("dotnet")
    for index, (assembly, use_services) in enumerate(TEST_ASSEMBLIES):
        command = coverlet_command(assembly, report, dotnet, merge=index > 0, use_services=use_services)
        run_stoppable(command)
    return json.loads(report.read_bytes())


def module_name(assembly, filename):
    if assembly == "Larasharp.Host.dll":
        return "Application"
    if assembly == "Larasharp.Installer.dll":
        return "Installer"
    path = Path(filename).resolve().relative_to(ROOT / "framework")
    return path.parts[0]


def has_code(folder):
    """An assembly without code has nothing to cover, so coverlet does not report it."""
    return any(not {"bin", "obj"} & set(path.relative_to(folder).parts) for path in folder.rglob("*.cs"))


def expected_assemblies():
    names = {"Larasharp.Host.dll", "Larasharp.Installer.dll"}
    for project in (ROOT / "framework").glob("*/*.csproj"):
        if has_code(project.parent):
            names.add(f"{project.stem}.dll")
    return names


def breakdown(report):
    missing_assemblies = expected_assemblies() - set(report)
    if missing_assemblies:
        sys.exit("Missing package coverage: " + ", ".join(sorted(missing_assemblies)))
    groups = defaultdict(lambda: [0, 0, 0, 0, 0, 0])
    for assembly, files in report.items():
        for filename, classes in files.items():
            counts = groups[module_name(assembly, filename)]
            for methods in classes.values():
                for method in methods.values():
                    add_method(counts, method)
    return groups


def add_method(counts, method):
    lines = method["Lines"].values()
    branches = method["Branches"]
    counts[0] += sum(hits > 0 for hits in lines)
    counts[1] += len(lines)
    counts[2] += sum(branch["Hits"] > 0 for branch in branches)
    counts[3] += len(branches)
    counts[4] += any(lines)
    counts[5] += bool(lines)


def check(report):
    groups = breakdown(report)
    expected = {path.name for path in (ROOT / "framework").iterdir()
                if path.is_dir() and path.name not in {"bin", "obj"} and has_code(path)}
    missing = (expected | {"Application", "Installer"}) - groups.keys()
    if missing:
        sys.exit("Missing module coverage: " + ", ".join(sorted(missing)))
    failures = []
    for name, counts in sorted(groups.items()):
        failures.extend(check_module(name, counts))
    if failures:
        sys.exit("Coverage must exceed 90% for each module: " + ", ".join(failures))


def check_module(name, counts):
    columns = []
    failures = []
    for metric, covered, total in zip(("lines", "branches", "methods"), counts[::2], counts[1::2]):
        percent = f"{covered / total:.2%}" if total else "n/a"
        columns.append(f"{metric} {percent}")
        if not total and metric == "branches":
            continue
        if covered * 10 <= total * 9:
            failures.append(f"{name} {metric} ({covered}/{total})")
    print(f"{name:24} " + "  ".join(columns))
    return failures


if __name__ == "__main__":
    exit_on_stop_signals()
    os.chdir(ROOT)
    with tempfile.TemporaryDirectory() as directory:
        check(collect(Path(directory)))
