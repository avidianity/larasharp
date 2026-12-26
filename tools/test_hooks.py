"""Exercise real Git hooks in a disposable repository with a recording check script."""

import os
import shutil
import subprocess
import sys
import tempfile
import unittest
from pathlib import Path
from unittest.mock import Mock, patch

import check
from test_check import GRANDCHILD_SCRIPT, process_alive, wait_until

SOURCE = Path(__file__).resolve().parents[1]
STUB = """from pathlib import Path
import os
import sys
if os.name == "posix":
    assert os.environ["PWD"] == str(Path.cwd())
data = Path("value").read_text()
print("check", *sys.argv[1:], data)
sys.exit(1 if data == "broken" else 0)
"""


class HookTests(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory(prefix="hook tests ")
        self.addCleanup(temporary.cleanup)
        self.repo = Path(temporary.name).resolve()
        self.command("git", "init", "-q", "-b", "main")
        self.command("git", "config", "user.name", "Test")
        self.command("git", "config", "user.email", "test@example.invalid")
        self.command("git", "config", "commit.gpgsign", "false")
        self.command("git", "config", "tag.gpgsign", "false")
        self.command("git", "config", "core.hooksPath", ".git/hooks")
        for name in ["tools/hook", "tools/verify.py", "tools/process.py", "lefthook.yml", ".lefthook/pre-push/outgoing.sh"]:
            (self.repo / name).parent.mkdir(parents=True, exist_ok=True)
            shutil.copy(SOURCE / name, self.repo / name)
        (self.repo / "tools/check.py").write_text(STUB)
        (self.repo / "tools/affected.py").write_text("")
        (self.repo / "tools/services.py").write_text(
            "import subprocess, sys\nsys.exit(subprocess.call(sys.argv[1:]))\n"
        )
        self.value = self.repo / "value"
        self.value.write_text("original")
        self.command("git", "add", ".")
        self.command("git", "commit", "-qm", "Initial")
        self.command("git", "config", "--unset", "core.hooksPath")
        self.command("lefthook", "install")

    def command(self, *args, success=True):
        result = subprocess.run(args, cwd=self.repo, capture_output=True, text=True)
        output = result.stdout + result.stderr
        self.assertEqual(result.returncode == 0, success, output)
        return output

    def test_partial_commit_rejects_bad_index_and_preserves_edits(self):
        self.value.write_text("broken")
        self.command("git", "add", "value")
        self.value.write_text("fixed")
        log = self.command("git", "commit", "-m", "Broken", success=False)
        self.assertIn("check precommit broken", log)
        self.assertEqual(self.value.read_text(), "fixed")
        self.assertEqual(self.command("git", "show", ":value"), "broken")
        self.command("git", "add", "value")
        self.command("git", "commit", "-m", "Fixed")

    def test_dirty_push_uses_commit_and_blocks_a_failed_check(self):
        remote = self.repo / ".git/target.git"
        self.command("git", "init", "--bare", str(remote))
        self.value.write_text("broken")
        self.command("git", "push", str(remote), "main")
        self.command("git", "add", "value")
        self.command("git", "-c", "core.hooksPath=.git/empty", "commit", "-qm", "Bad fixture")
        self.value.write_text("fixed")
        log = self.command("git", "push", str(remote), "main", success=False)
        self.assertIn("check verify broken", log)
        self.assertEqual(self.value.read_text(), "fixed")

    def push_from_topic(self, *references, success=True):
        """Push a new commit of the branch topic whose files differ from the working tree, and return its base and the log."""
        remote = self.repo / ".git/target.git"
        self.command("git", "init", "--bare", str(remote))
        base = self.command("git", "rev-parse", "HEAD").strip()
        self.command("git", "update-ref", "refs/remotes/origin/main", base)
        self.command("git", "checkout", "-qb", "topic")
        self.value.write_text("committed")
        self.command("git", "-c", "core.hooksPath=.git/empty", "commit", "-qam", "Topic")
        self.command("git", "tag", "v1")
        self.value.write_text("edited")
        return base, self.command("git", "push", str(remote), *references, success=success)

    def test_push_of_a_branch_checks_the_changes_of_its_commit(self):
        base, log = self.push_from_topic("topic")
        self.assertIn(f"check changed --base {base} committed", log)
        self.assertNotIn("check verify", log)

    def test_push_to_main_or_of_a_tag_runs_the_full_check(self):
        for references in (["topic:main"], ["v1"], ["topic", "topic:main"], ["topic", "v1"], ["topic:refs/other/topic"]):
            with self.subTest(references):
                self.setUp()
                _, log = self.push_from_topic(*references)
                self.assertEqual(1, log.count("check verify committed"), log)
                self.assertNotIn("check changed", log)

    def test_every_push_to_main_starts_the_full_check(self):
        """Lefthook compares files with a remote branch and must not skip the hook when it finds no difference."""
        without_hooks = ("git", "-c", "core.hooksPath=.git/empty")
        cases = {
            "commit that another remote branch has": [("git", "push", "origin", "HEAD:main")],
            "fast-forward": [
                ("git", "checkout", "-q", "main"), ("git", "merge", "--ff-only", "topic"), ("git", "push", "origin", "main")],
            "empty commit": [
                ("git", "checkout", "-q", "main"), (*without_hooks, "commit", "--allow-empty", "-qm", "Empty"),
                ("git", "push", "origin", "main")],
            "merge commit": [
                ("git", "checkout", "-q", "main"), (*without_hooks, "merge", "--no-ff", "-m", "Merge", "topic"),
                ("git", "push", "origin", "main")],
            "merge commit that another remote branch has": [
                (*without_hooks, "merge", "--no-ff", "-m", "Merge", "side"),
                (*without_hooks, "push", "origin", "topic"), ("git", "push", "origin", "HEAD:main")],
        }
        for name, (*steps, push) in cases.items():
            with self.subTest(name):
                self.setUp()
                self.command("git", "init", "--bare", str(self.repo / ".git/target.git"))
                self.command("git", "remote", "add", "origin", str(self.repo / ".git/target.git"))
                self.command(*without_hooks, "push", "-u", "origin", "main")
                self.command(*without_hooks, "checkout", "-qb", "side")
                self.command(*without_hooks, "commit", "--allow-empty", "-qm", "Side")
                self.command("git", "checkout", "-qb", "topic", "main")
                self.value.write_text("topic")
                self.command(*without_hooks, "commit", "-qam", "Topic")
                self.assertIn("check changed", self.command("git", "push", "-u", "origin", "topic"))
                for step in steps:
                    self.command(*step)
                log = self.command(*push)
                self.assertEqual(1, log.count("check verify"), log)

    def test_push_without_a_known_main_runs_the_full_check(self):
        remote = self.repo / ".git/target.git"
        self.command("git", "init", "--bare", str(remote))
        self.assertIn("check verify original", self.command("git", "push", str(remote), "main:topic"))

    def test_push_of_a_commit_without_the_selection_runs_the_full_check(self):
        self.command("git", "rm", "-q", "tools/affected.py")
        self.command("git", "commit", "-qm", "Old tools")
        _, log = self.push_from_topic("topic")
        self.assertIn("check verify committed", log)

    @unittest.skipIf(os.name == "nt", "Windows has no SIGTERM that a process can handle.")
    def test_a_stop_signal_to_the_hook_alone_ends_the_whole_check(self):
        shutil.copyfile(SOURCE / "tools/services.py", self.repo / "tools/services.py")
        pid, scratch = self.repo / ".git/pid", self.repo / ".git/scratch"
        scratch.mkdir()
        (self.repo / "tools/check.py").write_text(f"import sys\nsys.argv[1:] = [{str(pid)!r}]\n{GRANDCHILD_SCRIPT}")
        self.command("git", "-c", "core.hooksPath=.git/empty", "commit", "-qam", "Slow check")
        self.value.write_text("edited")
        head = self.command("git", "rev-parse", "HEAD").strip()
        environment = dict.fromkeys((*check.services.POSTGRES, "DRIVER_REDIS", "DRIVER_AZURE"), "configured")
        process = subprocess.Popen(
            [sys.executable, "-B", "tools/verify.py", "push"], cwd=self.repo, stdin=subprocess.PIPE, text=True,
            env=os.environ | environment | {"TMPDIR": str(scratch)})
        self.addCleanup(process.kill)
        process.stdin.write(f"refs/heads/main {head} refs/heads/main {'0' * 40}\n")
        process.stdin.close()
        self.assertTrue(wait_until(pid.exists))
        self.assertNotEqual([], list(scratch.iterdir()))
        grandchild = int(pid.read_text())
        process.terminate()
        self.assertEqual(128 + 15, process.wait(30))
        self.assertTrue(wait_until(lambda: not process_alive(grandchild)), "A process of the check survived.")
        self.assertEqual([], list(scratch.iterdir()))


class CheckModeTests(unittest.TestCase):
    def test_verify_runs_every_check_without_packaging(self):
        calls, lanes = [], []
        with patch.object(check, "run", side_effect=lambda *cmd, timeout=None: calls.append(cmd)), \
             patch.object(check, "run_lanes", side_effect=lambda *found: lanes.extend(found)):
            check.verify()

        first = [check.SECRETS, check.RESTORE, check.BUILD, check.QUALITY]
        self.assertEqual(first, calls[:4])
        self.assertEqual(list(check.SELF_TESTS), [cmd[2] for cmd in calls[4:]])
        steps = [step for lane in lanes for step in lane]
        suites = {check.integration(), *map(check.suite, check.FAST_TEST_PROJECTS)}
        self.assertEqual(os.name != "nt", "-failSkips" in check.integration()[0])
        self.assertEqual(suites | {(check.VULNERABILITIES, None), (check.FORMAT, None)}, set(steps))
        self.assertEqual(len(check.TEST_PROJECTS) + 2, len(steps))

    def test_unit_runs_fast_tiers_without_integration(self):
        calls = []
        with patch.object(check, "run", side_effect=lambda *cmd, timeout=None: calls.append((cmd, timeout))):
            check.unit()

        self.assertEqual((("dotnet", "build", "--no-restore"), None), calls[0])
        expected = [
            (("dotnet", "run", "--no-build", "--project", project), check.TEST_TIMEOUT)
            for project in check.FAST_TEST_PROJECTS
        ]
        self.assertEqual(expected, calls[1:])
        self.assertNotIn("tests/Integration", check.FAST_TEST_PROJECTS)

    def test_release_runs_verify_and_package_verification(self):
        calls = []
        with patch.object(check, "verify") as verify_mock, \
             patch.object(check, "run", side_effect=lambda *cmd, timeout=None: calls.append(cmd)):
            check.release()

        verify_mock.assert_called_once()
        self.assertEqual("tools/verify_packages.py", calls[0][2])

    def test_aot_mode_runs_verify_aot_script(self):
        calls = []
        with patch.object(check, "run", side_effect=lambda *cmd, timeout=None: calls.append(cmd)):
            check.aot()

        self.assertIn("tools/test_aot.py", check.SELF_TESTS)
        self.assertEqual("tools/verify_aot.py", calls[0][2])

    def test_run_reports_clear_error_on_timeout_and_kills_the_process_tree(self):
        process = Mock()
        process.wait.side_effect = subprocess.TimeoutExpired(cmd=["dotnet", "run"], timeout=180)
        with patch.object(check.subprocess, "Popen", return_value=process), \
             patch.object(check, "kill_process_tree") as kill_mock:
            with self.assertRaisesRegex(SystemExit, "Command timed out after 180s: dotnet run"):
                check.run("dotnet", "run", timeout=180)

        kill_mock.assert_called_once_with(process)


if __name__ == "__main__":
    unittest.main()
