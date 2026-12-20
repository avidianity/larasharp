"""Verify the Git index or outgoing commits without stashing edits."""

from pathlib import Path
import os
import subprocess
import sys
import tempfile
import time

ROOT = Path.cwd()
CHECK = Path("tools/check.py")


def git(*args, cwd=ROOT, env=None):
    return subprocess.check_output(
        ["git", *args], cwd=cwd, env=env, text=True
    ).strip()


def clean_environment():
    env = os.environ.copy()
    for key in git("rev-parse", "--local-env-vars").splitlines():
        env.pop(key, None)
    return env


def run_check(folder, mode):
    env = clean_environment()
    # MSBuild treats macOS /var and /private/var as separate project roots.
    env["PWD"] = str(folder.resolve())
    command = [sys.executable, "-B", str(CHECK), mode]
    if mode == "verify":
        command = [sys.executable, "-B", "tools/services.py", *command]
    subprocess.run(command, cwd=folder, env=env, check=True)


def commit():
    git("diff", "--cached", "--check")
    alternate = os.environ.get("GIT_INDEX_FILE")
    normal = not alternate or Path(alternate).resolve() == Path(git(
        "rev-parse", "--git-path", "index", env=clean_environment())).resolve()
    if normal and not git("diff", "--name-only") and not git("ls-files", "--others", "--exclude-standard"):
        run_check(ROOT, "precommit")
        return

    # Partial staging must never test the unstaged version of a file.
    with tempfile.TemporaryDirectory(prefix="staged-") as scratch:
        folder = Path(scratch).resolve()
        git("checkout-index", "--all", "--prefix=" + folder.as_posix() + "/")
        env = clean_environment()
        git("init", "--quiet", cwd=folder, env=env)
        git("add", "--force", "--all", cwd=folder, env=env)
        run_check(folder, "precommit")


def updates(lines):
    seen = set()
    for line in lines:
        _, local, _, _ = line.split()
        if not local.strip("0"):
            continue
        commit_id = git("rev-parse", "--verify", local + "^{commit}")
        if commit_id not in seen:
            seen.add(commit_id)
            yield commit_id


def push():
    head = git("rev-parse", "HEAD")
    for revision in updates(sys.stdin):
        if revision == head and not git("status", "--porcelain"):
            run_check(ROOT, "verify")
            continue

        with tempfile.TemporaryDirectory(prefix="outgoing-") as scratch:
            folder = Path(scratch).resolve()
            env = clean_environment()
            git("clone", "--quiet", "--shared", "--no-checkout", str(ROOT), str(folder), env=env)
            git("checkout", "--quiet", "--detach", revision, cwd=folder, env=env)
            run_check(folder, "verify")


if __name__ == "__main__":
    start = time.monotonic()
    try:
        {"commit": commit, "push": push}[sys.argv[1]]()
    except subprocess.CalledProcessError as error:
        if error.output:
            print(error.output, file=sys.stderr)
        sys.exit(error.returncode)
    finally:
        print(f"Verification took {time.monotonic() - start:.1f}s")
