"""Run Stryker.NET mutation testing and report per-module mutation scores."""

import argparse
from collections import defaultdict
from decimal import Decimal
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile

from process import exit_on_stop_signals, run_stoppable

ROOT = Path(__file__).resolve().parents[1]
FAST_FILTER = "FullyQualifiedName!~Larasharp.Tests.Integration"
APP_FOLDERS = {"app", "bootstrap", "config", "routes"}
STATUS_INDEX = {"Killed": 0, "Timeout": 1, "Survived": 2, "NoCoverage": 3}


def parse_args(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--module", action="append", default=[], help="Framework module name to mutate (repeatable)")
    parser.add_argument("--mutate", action="append", default=[], help="Stryker mutate glob pattern (repeatable)")
    parser.add_argument("--since", help="Only mutate files changed since the given git ref")
    parser.add_argument("--fast", action="store_true", help="Run without integration services or integration tests")
    parser.add_argument("--min-score", type=Decimal, help="Fail if any tested module scores below this percentage")
    parser.add_argument("--report", type=Path, help="Copy Stryker JSON report to this path")
    parser.add_argument("--html", type=Path, help="Copy Stryker HTML report to this path")
    parser.add_argument("--concurrency", type=int, help="Override Stryker worker concurrency")
    return parser.parse_args(argv)


def resolve_module_project(name, root=ROOT):
    if name == "Application":
        candidate = root / "app" / "Larasharp.App.csproj"
        return candidate.name if candidate.is_file() else None
    if name == "Installer":
        candidate = root / "installer" / "Larasharp.Installer.csproj"
        return candidate.name if candidate.is_file() else None
    folder = root / "framework" / name
    if folder.is_dir():
        projects = sorted(folder.glob("*.csproj"))
        if len(projects) == 1:
            return projects[0].name
    return None


def build_command(output_dir, args, root=ROOT):
    command = [
        "dotnet", "tool", "run", "dotnet-stryker", "--",
        "--config-file", "stryker-config.json",
        "--output", str(output_dir),
        "--skip-version-check",
    ]
    single_project = resolve_module_project(args.module[0], root) if len(args.module) == 1 and not args.mutate else None
    if single_project:
        command.extend(["--project", single_project])
    else:
        globs = [*args.mutate, *(f"**/{name}/**/*.cs" for name in args.module)]
        for pattern in globs:
            command.extend(["--mutate", pattern])
    if args.since:
        command.append(f"--since:{args.since}")
    if args.fast:
        command.extend(["--test-case-filter", FAST_FILTER])
    if args.concurrency:
        command.extend(["--concurrency", str(args.concurrency)])
    if not args.fast:
        return [sys.executable, "-B", "tools/services.py", *command]
    return command


def collect(folder, args):
    subprocess.run(["dotnet", "tool", "restore"], check=True)
    subprocess.run(["dotnet", "build", "-p:RestoreLockedMode=true", "-p:ContinuousIntegrationBuild=false"], check=True)
    output_dir = folder / "out"
    run_stoppable(build_command(output_dir, args))
    reports = output_dir / "reports"
    report_path = reports / "mutation-report.json"
    if not report_path.is_file():
        sys.exit("Missing Stryker mutation report.")
    copy_if_requested(report_path, args.report)
    copy_if_requested(reports / "mutation-report.html", args.html)
    return json.loads(report_path.read_bytes())


def copy_if_requested(source, destination):
    if destination and source.is_file():
        destination.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(source, destination)


def module_name(filename, root=ROOT):
    path = Path(filename)
    try:
        relative = path.resolve().relative_to(root.resolve())
    except ValueError:
        relative = path
    parts = relative.parts
    if len(parts) >= 2 and parts[0] == "framework":
        return parts[1]
    if parts and parts[0] == "installer":
        return "Installer"
    if parts and parts[0] in APP_FOLDERS:
        return "Application"
    return parts[0] if parts else "Unknown"


def breakdown(report, root=ROOT):
    files = report.get("files")
    if not isinstance(files, dict):
        sys.exit("Invalid Stryker mutation report.")
    groups = defaultdict(lambda: [0, 0, 0, 0])
    for filename, entry in files.items():
        counts = groups[module_name(filename, root)]
        for mutant in entry.get("mutants", []):
            index = STATUS_INDEX.get(mutant.get("status"))
            if index is not None:
                counts[index] += 1
    return groups


def score_percent(counts):
    detected = counts[0] + counts[1]
    tested = detected + counts[2] + counts[3]
    if not tested:
        return None
    return (Decimal(detected) * Decimal(100)) / Decimal(tested)


def format_row(name, counts):
    detected = counts[0] + counts[1]
    tested = detected + counts[2] + counts[3]
    score = score_percent(counts)
    percent = f"{score:.2f}%" if score is not None else "n/a"
    return (f"{name:24} score {percent:>7}  killed {counts[0]:4d}  timeout {counts[1]:3d}"
            f"  survived {counts[2]:4d}  no-cov {counts[3]:4d}  total {tested:4d}")


def check(report, min_score=None, allow_empty=False, root=ROOT):
    groups = breakdown(report, root)
    totals = [0, 0, 0, 0]
    failures = []
    for name, counts in sorted(groups.items()):
        if not sum(counts):
            continue
        for index in range(4):
            totals[index] += counts[index]
        print(format_row(name, counts))
        score = score_percent(counts)
        if min_score is not None and score is not None and score < min_score:
            failures.append(f"{name} ({score:.2f}% < {min_score}%)")
    if not sum(totals):
        if allow_empty:
            print("No testable mutants found.")
            return
        sys.exit("No testable mutants found.")
    print("-" * 92)
    print(format_row("Total", totals))
    if failures:
        sys.exit("Mutation score below minimum: " + ", ".join(failures))


def main(argv=None):
    args = parse_args(argv)
    os.chdir(ROOT)
    with tempfile.TemporaryDirectory() as directory:
        report = collect(Path(directory), args)
    check(report, min_score=args.min_score, allow_empty=bool(args.since))


if __name__ == "__main__":
    exit_on_stop_signals()
    main()
