"""Run local and CI verification checks for Larasharp."""

import json
import subprocess
import sys

TEST_TIMEOUT = 180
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
)


def run(*command, timeout=None):
    try:
        subprocess.run(list(command), check=True, timeout=timeout)
    except subprocess.TimeoutExpired:
        sys.exit(f"Command timed out after {timeout}s: {' '.join(command)}")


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
