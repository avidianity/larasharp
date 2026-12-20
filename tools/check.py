"""Run local and CI verification checks for Larasharp."""

import json
import subprocess
import sys


def run(*command):
    subprocess.run(list(command), check=True)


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


def verify():
    precommit()
    check_vulnerabilities()
    run(sys.executable, "-B", "tools/test_coverage.py")
    run(sys.executable, "-B", "tools/test_mutation.py")
    run(sys.executable, "-B", "tools/test_hooks.py")
    run("dotnet", "run", "--no-build", "--project", "tests")
    run(sys.executable, "-B", "tools/verify_packages.py")


if __name__ == "__main__":
    modes = {
        "precommit": precommit,
        "verify": verify,
        "vulnerabilities": check_vulnerabilities,
    }
    if len(sys.argv) != 2 or sys.argv[1] not in modes:
        sys.exit("Usage: python3 -B tools/check.py <precommit|verify|vulnerabilities>")
    modes[sys.argv[1]]()
