"""Run local and CI verification checks for Larasharp."""

import json
import os
import signal
import subprocess
import sys

TEST_TIMEOUT = 600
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
    "tools/test_sql_translation_app.py",
)


def run(*command, timeout=None):
    """Run a command in its own process group and kill the whole group on timeout or interrupt."""
    if os.name == "nt":
        process = subprocess.Popen(list(command), creationflags=subprocess.CREATE_NEW_PROCESS_GROUP)
    else:
        process = subprocess.Popen(list(command), start_new_session=True)
    try:
        returncode = process.wait(timeout=timeout)
    except subprocess.TimeoutExpired:
        kill_process_tree(process)
        sys.exit(f"Command timed out after {timeout}s: {' '.join(command)}")
    except BaseException:
        kill_process_tree(process)
        raise
    if returncode != 0:
        raise subprocess.CalledProcessError(returncode, list(command))


def kill_process_tree(process):
    """Kill a process started by run() together with every descendant in its process group."""
    if os.name == "nt":
        subprocess.run(
            ["taskkill", "/T", "/F", "/PID", str(process.pid)],
            stdout=subprocess.DEVNULL,
            stderr=subprocess.DEVNULL,
            check=False,
        )
    else:
        try:
            os.killpg(process.pid, signal.SIGKILL)
        except ProcessLookupError:
            pass
    if process.poll() is None:
        process.kill()
    process.wait()


def project_vulnerabilities(project):
    for framework in project.get("frameworks", []):
        packages = framework.get("topLevelPackages", []) + framework.get("transitivePackages", [])
        for pkg in packages:
            for vuln in pkg.get("vulnerabilities", []):
                yield f"{project['path']}: {pkg['id']} {pkg.get('resolvedVersion')} ({vuln.get('severity')})"


def check_vulnerabilities():
    output = subprocess.check_output(
        ["dotnet", "package", "list", "--vulnerable", "--include-transitive", "--format", "json"],
        text=True,
    )
    report = json.loads(output)
    findings = [item for project in report.get("projects", []) for item in project_vulnerabilities(project)]
    if findings:
        sys.exit("Vulnerable NuGet packages detected:\n" + "\n".join(findings))
    print("Vulnerability scan passed (0 vulnerable direct or transitive packages).")


def precommit():
    run("gitleaks", "dir", "--no-banner", ".")
    run("dotnet", "restore", "--locked-mode")
    run("dotnet", "build", "--no-restore")
    run("dotnet", "format", "style", "Larasharp.slnx", "--no-restore",
        "--diagnostics", "IDE0005", "--severity", "hidden", "--verify-no-changes")
    run("codeint", "check", "--ignore-baseline", "--format", "text")


def unit():
    run("dotnet", "build", "--no-restore")
    for project in FAST_TEST_PROJECTS:
        run("dotnet", "run", "--no-build", "--project", project, timeout=TEST_TIMEOUT)


def verify():
    precommit()
    check_vulnerabilities()
    for script in SELF_TESTS:
        run(sys.executable, "-B", script)
    for project in TEST_PROJECTS:
        run("dotnet", "run", "--no-build", "--project", project, timeout=TEST_TIMEOUT)


def aot():
    run(sys.executable, "-B", "tools/verify_aot.py")


def release():
    verify()
    run(sys.executable, "-B", "tools/verify_packages.py")


if __name__ == "__main__":
    modes = {
        "precommit": precommit,
        "unit": unit,
        "verify": verify,
        "release": release,
        "vulnerabilities": check_vulnerabilities,
        "aot": aot,
    }
    if len(sys.argv) != 2 or sys.argv[1] not in modes:
        sys.exit("Usage: python3 -B tools/check.py <precommit|unit|verify|release|vulnerabilities|aot>")
    modes[sys.argv[1]]()
