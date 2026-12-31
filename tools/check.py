"""Run local and CI verification checks for Larasharp."""

import argparse
from concurrent.futures import FIRST_EXCEPTION, ThreadPoolExecutor, wait
import json
import os
import re
import subprocess
import sys
import tempfile
import threading
import time

import affected
from process import exit_on_stop_signals, kill_process_tree, start
import services

TEST_TIMEOUT = 900
TEST_PROJECTS = (
    "tests/Architecture",
    "tests/Unit",
    "tests/Feature",
    "tests/Integration",
)
FAST_TEST_PROJECTS = TEST_PROJECTS[:-1]
SELF_TESTS = (
    "tools/test_coverage.py",
    "tools/test_mutation.py",
    "tools/test_hooks.py",
    "tools/test_services.py",
    "tools/test_report.py",
    "tools/test_aot.py",
    "tools/test_check.py",
    "tools/test_affected.py",
    "tools/test_guide.py",
    "tools/test_cells_listener.py",
    "tools/test_cells_proof.py",
    "tools/test_dependencies.py",
    "tools/test_sql_translation_app.py",
    "tools/test_verify_packages.py",
)
SECRETS = ("gitleaks", "dir", "--no-banner", ".")
RESTORE = ("dotnet", "restore", "--locked-mode")
BUILD = ("dotnet", "build", "--no-restore")
FORMAT = ("dotnet", "format", "style", "Larasharp.slnx", "--no-restore",
          "--diagnostics", "IDE0005", "--severity", "hidden", "--verify-no-changes")
QUALITY = ("codeint", "check", "--ignore-baseline", "--format", "text")
VULNERABILITIES = (sys.executable, "-B", "tools/check.py", "vulnerabilities")
PACKAGE_SCAN = ("dotnet", "package", "list", "--vulnerable", "--include-transitive", "--format", "json")
SCAN_ATTEMPTS = 3
SCAN_PAUSE = 5
# With fewer cores the lanes slow each other down so much that timing in the tests becomes unreliable.
PARALLEL_CORES = 8
SHOWN_LINES = 3


def run(*command, timeout=None, output=None, started=None):
    """Run a command in its own process group and kill the whole group on timeout or interrupt."""
    process = start(command, stdout=output, stderr=subprocess.STDOUT if output else None)
    try:
        if started:
            started(process)
        returncode = process.wait(timeout=timeout)
    except subprocess.TimeoutExpired:
        kill_process_tree(process)
        sys.exit(f"Command timed out after {timeout}s: {' '.join(command)}")
    except BaseException:
        kill_process_tree(process)
        raise
    if returncode != 0:
        raise subprocess.CalledProcessError(returncode, list(command))


def project_vulnerabilities(project):
    for framework in project.get("frameworks", []):
        packages = framework.get("topLevelPackages", []) + framework.get("transitivePackages", [])
        for pkg in packages:
            for vuln in pkg.get("vulnerabilities", []):
                yield f"{project['path']}: {pkg['id']} {pkg.get('resolvedVersion')} ({vuln.get('severity')})"


def scan_packages():
    """Return the report of NuGet. A failed command, such as one without an answer from the server, is tried again."""
    for attempt in range(1, SCAN_ATTEMPTS + 1):
        result = subprocess.run(PACKAGE_SCAN, stdout=subprocess.PIPE, text=True)
        if result.returncode == 0:
            return json.loads(result.stdout)
        print(result.stdout, f"The package scan failed (attempt {attempt} of {SCAN_ATTEMPTS}).", sep="\n", flush=True)
        if attempt < SCAN_ATTEMPTS:
            time.sleep(SCAN_PAUSE)
    raise subprocess.CalledProcessError(result.returncode, PACKAGE_SCAN)


def check_vulnerabilities():
    report = scan_packages()
    if report.get("problems") or not report.get("projects"):
        sys.exit("The package scan is not complete:\n" + json.dumps(report, indent=2))
    findings = [item for project in report["projects"] for item in project_vulnerabilities(project)]
    if findings:
        sys.exit("Vulnerable NuGet packages detected:\n" + "\n".join(findings))
    print("Vulnerability scan passed (0 vulnerable direct or transitive packages).")


def skipped_tests(lines):
    """Return the names of the tests that xUnit skipped in its output, below each reason."""
    lines = [re.sub(r"\x1b\[[\d;]*m", "", line) for line in lines]
    reasons = {}
    for line, following in zip(lines, [*lines[1:], ""]):
        if line.endswith(" [SKIP]"):
            reasons.setdefault(following.strip(), []).append(line.removesuffix(" [SKIP]").strip())
    return [text for reason, names in reasons.items()
            for text in (f"SKIPPED {len(names)}: {reason}", *(f"  {name}" for name in names))]


class Lanes:
    """Runs lists of commands at the same time. The first failure stops every lane."""

    def __init__(self):
        self._processes = []
        self._lock = threading.Lock()
        self._stopped = False

    def run(self, *lanes):
        """Run each lane from its first to its last (command, timeout) pair."""
        with ThreadPoolExecutor(max_workers=len(lanes)) as pool:
            futures = [pool.submit(self._run_lane, lane) for lane in lanes]
            try:
                done, _ = wait(futures, return_when=FIRST_EXCEPTION)
            finally:
                self._stop()
        # Stopping makes the other lanes fail too, so only the first failure counts.
        for future in [*done, *futures]:
            future.result()

    def _run_lane(self, lane):
        for command, timeout in lane:
            if self._stopped:
                return
            self._run_step(command, timeout)

    def _run_step(self, command, timeout):
        start = time.monotonic()
        result = "failed"
        with tempfile.TemporaryFile() as output:
            try:
                run(*command, timeout=timeout, output=output, started=self._track)
                result = "passed"
            finally:
                output.seek(0)
                lines = output.read().decode("utf-8", "replace").splitlines()
                self._report(command, result, time.monotonic() - start, lines)

    def _report(self, command, result, seconds, lines):
        with self._lock:
            if self._stopped and result == "failed":
                result = "stopped"
            if result == "stopped":
                lines = []
            elif result == "passed":
                lines = [*skipped_tests(lines), *[line for line in lines if line.strip()][-SHOWN_LINES:]]
            print(f"[{result} after {seconds:.1f}s] {' '.join(command)}", *lines, sep="\n", flush=True)

    def _track(self, process):
        with self._lock:
            self._processes.append(process)
            if self._stopped:
                kill_process_tree(process)

    def _stop(self):
        with self._lock:
            self._stopped = True
            for process in self._processes:
                if process.poll() is None:
                    kill_process_tree(process)


def available_cores():
    return len(os.sched_getaffinity(0)) if hasattr(os, "sched_getaffinity") else os.cpu_count() or 1


def run_lanes(*lanes):
    """Run the lanes at the same time, or one after another on a machine with few cores."""
    lanes = [lane for lane in lanes if lane]
    if not lanes:
        return
    if available_cores() < PARALLEL_CORES:
        lanes = [[step for lane in lanes for step in lane]]
    Lanes().run(*lanes)


def suite(project, *arguments):
    """Return the command of a test suite and its timeout."""
    return ("dotnet", "run", "--no-build", "--project", project, *(("--", *arguments) if arguments else ())), TEST_TIMEOUT


def integration(*filters):
    # A skipped test means that a service is missing here, so it must not pass. Windows skips the tests of POSIX signals.
    strict = () if os.name == "nt" else ("-failSkips",)
    return suite("tests/Integration", *strict, *filters)


def precommit():
    for command in (SECRETS, RESTORE, BUILD, FORMAT, QUALITY):
        run(*command)


def unit():
    run(*BUILD)
    for project in FAST_TEST_PROJECTS:
        command, timeout = suite(project)
        run(*command, timeout=timeout)


def self_tests(scripts=SELF_TESTS):
    for script in scripts:
        run(sys.executable, "-B", script)


def verify():
    for command in (SECRETS, RESTORE, BUILD, QUALITY):
        run(*command)
    self_tests()
    run_lanes(
        [integration()],
        [*map(suite, FAST_TEST_PROJECTS), (VULNERABILITIES, None), (FORMAT, None)],
    )


def changed(base, is_dry_run):
    """Run only the tests that the changes since the merge base with a ref can affect."""
    repository = affected.Repository()
    paths = affected.changed_files(base)
    selection = affected.select(paths, repository)
    needed = repository.services(repository.folders if selection.everything else selection.folders)
    print(f"Changed files since the merge base with {base}: {'unknown' if paths is None else len(paths)}")
    print(*affected.describe(selection, repository), sep="\n")
    print(f"Services: {', '.join(needed) or 'none'}", flush=True)
    if is_dry_run:
        return
    run(*SECRETS)
    self_tests(SELF_TESTS if selection.everything else selection.checks)
    if selection.runs_code:
        run(*RESTORE)
        run(*BUILD)
        with services.services(services.planned_services(needed)):
            run_lanes(*selected_lanes(selection, repository))


def selected_lanes(selection, repository):
    """Return the integration tests and the fast suites of a selection as two lanes."""
    chosen = {name: affected.filters(name, selection, repository) for name in affected.SUITES}
    slow_filters = chosen.pop("Integration")
    slow = [] if slow_filters is None else [integration(*slow_filters)]
    fast = [suite(f"tests/{name}", *filters) for name, filters in chosen.items() if filters is not None]
    return slow, [suite("tests/Architecture"), *fast]


def aot():
    run(sys.executable, "-B", "tools/verify_aot.py")


def release():
    verify()
    run(sys.executable, "-B", "tools/verify_packages.py")
    run(sys.executable, "-B", "tools/verify_cells.py")


def main():
    modes = {
        "precommit": precommit,
        "unit": unit,
        "changed": changed,
        "verify": verify,
        "release": release,
        "vulnerabilities": check_vulnerabilities,
        "aot": aot,
        "selftests": self_tests,
    }
    parser = argparse.ArgumentParser(description=__doc__)
    commands = parser.add_subparsers(dest="mode", required=True, metavar="|".join(modes))
    for name in modes:
        command = commands.add_parser(name)
        if name == "changed":
            command.add_argument("--base", default="origin/main", help="Compare with the merge base of this ref")
            command.add_argument("--dry-run", action="store_true", help="Print the selection and run nothing")
    options = parser.parse_args()
    exit_on_stop_signals()
    if options.mode == "changed":
        try:
            changed(options.base, options.dry_run)
        except RuntimeError as error:
            sys.exit(str(error))
    else:
        modes[options.mode]()


if __name__ == "__main__":
    main()
