"""Run local checks or compare a clean candidate with an accepted revision."""

import argparse
from concurrent.futures import ThreadPoolExecutor
import json
import shutil
import sys
import subprocess
import tempfile
from pathlib import Path

from projects import check_projects, output
from proof import require, requirements, verify_junit_report
from risk import approval, classify, violations

HERE = Path(__file__).resolve().parent
TEST = "tests/Larasharp.Tests.csproj"
SOURCE = ("app", "framework", "routes", "config", "bootstrap")
RUNTIME = (*SOURCE, "lang", "database")


def run(root, *args):
    subprocess.run(args, cwd=root, check=True)


def git(root, *args):
    return subprocess.check_output(["git", *args], cwd=root)


def files(root, revision, folder):
    names = git(root, "ls-tree", "-rz", "--name-only", revision, "--", folder)
    return [path.decode() for path in names.split(b"\0") if path]


def blob(root, revision, path):
    return git(root, "show", f"{revision}:{path}")


def ledger(root, policy):
    entries = {}
    for path in (root / "work").rglob("*.md"):
        require(not path.is_symlink(), f"symlink {path}")
        entries[path.relative_to(root / "work").as_posix()] = path.read_text(encoding="utf-8")
    return requirements(entries, policy["checks"])


def compare(root, base, head, policy, cases):
    old = {name[5:]: blob(root, base, name).decode() for name in files(root, base, "work")
           if name.endswith(".md")}
    lost = requirements(old, policy["checks"]) - cases
    paths = git(root, "diff", "--no-renames", "--name-only", "-z", base, head).split(b"\0")
    previous = set(files(root, base, "."))
    changes = []
    for raw in filter(None, paths):
        name = raw.decode()
        before = blob(root, base, name) if name in previous else b""
        after = (root / name).read_bytes() if (root / name).is_file() else b""
        changes.append((name, before.decode(errors="replace"), after.decode(errors="replace")))
    return classify(policy, changes, lost)


def suite(root, cases, *, fast=False):
    command = ("run", "--no-build", "--project", TEST, "--", "-preEnumerateTheories")
    if fast:
        command += ("-trait-", "Category=Integration")
    discovered = output(root, *command, "-list", "tests/json")
    with tempfile.TemporaryDirectory() as folder:
        report = Path(folder) / "results.xml"
        run(root, "dotnet", *command, "-result-junit", str(report))
        return verify_junit_report(report, discovered, cases)


def overlay_runtime(root, clean):
    for name in RUNTIME:
        lock = clean / name / "packages.lock.json"
        accepted = lock.read_bytes() if lock.is_file() else None
        shutil.rmtree(clean / name)
        shutil.copytree(root / name, clean / name, ignore=shutil.ignore_patterns("bin", "obj", "packages.lock.json"))
        if accepted is not None:
            lock.write_bytes(accepted)


def original_suite(root, base):
    with tempfile.TemporaryDirectory() as folder:
        clean = Path(folder).resolve()
        for name in files(root, base, "."):
            target = clean / name
            target.parent.mkdir(parents=True, exist_ok=True)
            target.write_bytes(blob(root, base, name))
        run(clean, "dotnet", "build", "-p:RestoreLockedMode=true")
        original = suite(clean, set())
        overlay_runtime(root, clean)
        if (clean / "framework/Mail/Contracts/IMailTransport.cs").exists() and not (clean / "tests/Architecture/ModuleLayoutTests.cs").exists():
            # xUnit includes both transport types in the names of the mailer selection cases.
            for transport in ("SmtpMailTransport", "SendGridMailTransport"):
                previous = f"typeof(Larasharp.Framework.Mail.{transport})"
                current = f"typeof(Larasharp.Framework.Mail.Transports.{transport})"
                original = {case.replace(previous, current) for case in original}
            # Import relocated types for the accepted suite during the namespace transition.
            namespaces = ("Authorization.Contracts", "Cache.Contracts", "Events.Contracts", "Filesystem.Contracts",
                          "Logging.Contracts", "Mail.Contracts", "Mail.Transports", "Notifications.Contracts",
                          "Notifications.Messages", "Notifications.Transports", "Queue.Contracts", "Validation.Contracts")
            (clean / "tests/RelocatedImports.cs").write_text("".join(
                f"global using Larasharp.Framework.{name};\n" for name in namespaces))
        run(clean, "dotnet", "build", "--no-incremental", "-p:RestoreLockedMode=true")
        require(original == suite(clean, set()), "original test selection changed")
        return original


def unchanged(root, head):
    require(git(root, "rev-parse", "HEAD").decode().strip() == head, "candidate changed")
    require(not git(root, "status", "--porcelain"), "verify requires a clean checkout")


def scan_secrets(root, head, base):
    if head:
        revisions = f"{base}..{head}" if base else head
        run(root, "gitleaks", "git", "--redact", "--no-banner", "--log-opts=" + revisions, ".")
        run(root, "gitleaks", "dir", "--redact", "--no-banner", ".")
    else:
        run(root, "gitleaks", "git", "--pre-commit", "--staged", "--redact", "--no-banner", ".")


def verify(root, full, base):
    policy = json.loads((HERE / "policy.json").read_bytes())
    head = git(root, "rev-parse", "HEAD").decode().strip() if full else None
    if full:
        unchanged(root, head)
    cases = ledger(root, policy)
    if base:
        base = plan(root, base, head, policy, cases)
    elif full:
        print("Bootstrap only. No automatic approval.", head)
    check_source(root)
    scan_secrets(root, head, base)
    build(root, full, policy)
    executed = verify_code(root, cases, full)
    if base:
        compare_suite(root, base, executed)
    if full:
        check_contract(root, base)
        run(root, "dotnet", "run", "--file", "tools/CheckTemplate.cs", "--", "--codeint")
        unchanged(root, head)
        print("Passed", [check for check in policy["checks"] if base or check != "baseline"])


def check_contract(root, base):
    command = ("dotnet", "run", "--no-build", "--project", "app/Larasharp.App.csproj", "--", "contract:check")
    snapshot = "contract/openapi.json"
    if not base or snapshot not in files(root, base, "contract"):
        run(root, *command)
        return
    with tempfile.TemporaryDirectory() as folder:
        previous = Path(folder) / "accepted.json"
        previous.write_bytes(blob(root, base, snapshot))
        run(root, *command, "--released", str(previous))


def verify_code(root, cases, full):
    with ThreadPoolExecutor(max_workers=2) as executor:
        analysis = executor.submit(run, root, "codeint", "check", "--ignore-baseline", "--format", "text")
        imports = executor.submit(run, root, "dotnet", "format", "style", "Larasharp.slnx", "--no-restore",
                                  "--diagnostics", "IDE0005", "--severity", "hidden", "--verify-no-changes") if full else None
        executed = suite(root, cases, fast=not full)
        if imports:
            imports.result()
        print(f"Verified {len(executed)} cases", flush=True)
        analysis.result()
    return executed


def compare_suite(root, base, executed):
    try:
        require(original_suite(root, base) <= executed, "candidate removed original tests")
    except Exception:
        print("CRITICAL: original suite failed. Merge blocked.")
        raise


def build(root, full, policy):
    if full:
        run(root, sys.executable, "-B", "-m", "unittest",
            "discover", "-s", str(HERE))
        run(root, "dotnet", "restore", "--locked-mode")
        run(root, "dotnet", "restore", "tools/release", "--locked-mode")
        check_projects(root, policy)
        run(root, "dotnet", "run", "--no-restore", "--project", "tools/release", "--", "self-test")
        run(root, "dotnet", "build", "--no-restore")
    else:
        run(root, "dotnet", "build", "-p:RestoreLockedMode=true")


def check_source(root):
    errors = [error for folder in SOURCE for path in (root / folder).rglob("*.cs")
              if not {"bin", "obj"} & set(path.relative_to(root).parts)
              for error in violations(path.relative_to(root).as_posix(), path.read_text(encoding="utf-8"))]
    require(not errors, "\n".join(errors))


def plan(root, base, head, policy, cases):
    base = git(root, "rev-parse", "--verify", f"{base}^{{commit}}").decode().strip()
    trusted = files(root, base, "tools/factory")
    require("tools/factory/gate.py" in trusted, "base does not contain Factory")
    for name in trusted:
        require((HERE / Path(name).name).read_bytes().replace(b"\r\n", b"\n") == blob(root, base, name),
                f"run the accepted base gate: {name}")
    tier, reasons = compare(root, base, head, policy, cases)
    print(base, head, tier, reasons, policy["evidence"][tier], approval(tier, base, head, None))
    return base


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("command", choices=("precommit", "verify"))
    parser.add_argument("--base")
    args = parser.parse_args()
    if args.base and args.command != "verify":
        parser.error("--base requires verify")
    try:
        verify(Path.cwd(), args.command == "verify", args.base)
    except subprocess.CalledProcessError as error:
        sys.exit(error.returncode)
    except ValueError as error:
        sys.exit(str(error))
