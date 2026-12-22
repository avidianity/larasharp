"""Exercise real Git hooks in a disposable repository with a recording check script."""

import shutil
import subprocess
import tempfile
import unittest
from pathlib import Path
from unittest.mock import Mock, patch

import check

SOURCE = Path(__file__).resolve().parents[1]
STUB = """from pathlib import Path
import os
import sys
if os.name == "posix":
    assert os.environ["PWD"] == str(Path.cwd())
data = Path("value").read_text()
print("check", sys.argv[1], data)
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
        self.command("git", "config", "core.hooksPath", ".git/hooks")
        for name in ["tools/hook", "tools/verify.py", "lefthook.yml"]:
            (self.repo / name).parent.mkdir(exist_ok=True)
            shutil.copyfile(SOURCE / name, self.repo / name)
        (self.repo / "tools/check.py").write_text(STUB)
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


class CheckModeTests(unittest.TestCase):
    def test_verify_runs_self_tests_and_timed_suite_without_packaging(self):
        calls = []

        def fake_run(*command, timeout=None):
            calls.append((command, timeout))

        with patch.object(check, "precommit") as precommit_mock, \
             patch.object(check, "check_vulnerabilities") as vuln_mock, \
             patch.object(check, "run", side_effect=fake_run):
            check.verify()

        precommit_mock.assert_called_once()
        vuln_mock.assert_called_once()
        scripts = [cmd[2] for cmd, _ in calls if len(cmd) == 3 and cmd[1] == "-B"]
        self.assertEqual(list(check.SELF_TESTS), scripts)
        self.assertNotIn("tools/verify_packages.py", scripts)
        test_calls = calls[len(check.SELF_TESTS):]
        expected_calls = [
            (("dotnet", "run", "--no-build", "--project", project), check.TEST_TIMEOUT)
            for project in check.TEST_PROJECTS
        ]
        self.assertEqual(expected_calls, test_calls)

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
