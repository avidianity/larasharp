"""Verify the Git index or outgoing commits without stashing edits."""

from pathlib import Path
import os
import subprocess
import sys
import tempfile
import time

from process import exit_on_stop_signals, run_stoppable

ROOT = Path.cwd()
CHECK = Path("tools/check.py")
MAIN = "refs/heads/main"
UPSTREAM = "refs/remotes/origin/main"


def git(*args, cwd=ROOT, env=None):
    return subprocess.check_output(
        ["git", *args], cwd=cwd, env=env, text=True
    ).strip()


def clean_environment():
    env = os.environ.copy()
    for key in git("rev-parse", "--local-env-vars").splitlines():
        env.pop(key, None)
    return env


def run_check(folder, mode, *arguments):
    env = clean_environment()
    # MSBuild treats macOS /var and /private/var as separate project roots.
    env["PWD"] = str(folder.resolve())
    command = [sys.executable, "-B", str(CHECK), mode, *arguments]
    if mode == "verify":
        command = [sys.executable, "-B", "tools/services.py", *command]
    run_stoppable(command, cwd=folder, env=env)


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
    """Return each outgoing commit once, and whether it needs the full check: anything but a branch other than main does."""
    commits = {}
    for line in lines:
        _, local, remote, _ = line.split()
        if not local.strip("0"):
            continue
        commit_id = git("rev-parse", "--verify", local + "^{commit}")
        is_branch = remote.startswith("refs/heads/") and remote != MAIN
        commits[commit_id] = commits.get(commit_id, False) or not is_branch
    return commits.items()


def outgoing_check(revision, is_full):
    """Return the check of a commit: only the affected tests when its difference from main is known."""
    if not is_full:
        try:
            # The checks of an older commit cannot select tests.
            subprocess.run(["git", "cat-file", "-e", revision + ":tools/affected.py"], check=True, stderr=subprocess.DEVNULL)
            return "changed", "--base", git("merge-base", UPSTREAM, revision)
        except subprocess.CalledProcessError:
            pass
    return ("verify",)


def push():
    head = git("rev-parse", "HEAD")
    for revision, is_full in updates(sys.stdin):
        check = outgoing_check(revision, is_full)
        if revision == head and not git("status", "--porcelain"):
            run_check(ROOT, *check)
            continue

        with tempfile.TemporaryDirectory(prefix="outgoing-") as scratch:
            folder = Path(scratch).resolve()
            env = clean_environment()
            git("clone", "--quiet", "--shared", "--no-checkout", str(ROOT), str(folder), env=env)
            git("checkout", "--quiet", "--detach", revision, cwd=folder, env=env)
            run_check(folder, *check)


if __name__ == "__main__":
    start = time.monotonic()
    exit_on_stop_signals()
    try:
        {"commit": commit, "push": push}[sys.argv[1]]()
    except subprocess.CalledProcessError as error:
        if error.output:
            print(error.output, file=sys.stderr)
        sys.exit(error.returncode)
    finally:
        print(f"Verification took {time.monotonic() - start:.1f}s")
