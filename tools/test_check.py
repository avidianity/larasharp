"""Unit tests for the local and CI verification runner."""

import contextlib
import io
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import time
import unittest
from unittest.mock import Mock, patch

import affected
import apicompat
import check

GRANDCHILD_SCRIPT = """
import os
import subprocess
import sys
import time

grandchild = subprocess.Popen([sys.executable, "-c", "import time; time.sleep(60)"])
with open(sys.argv[1] + ".new", "w", encoding="utf-8") as handle:
    handle.write(str(grandchild.pid))
os.replace(sys.argv[1] + ".new", sys.argv[1])
time.sleep(60)
"""


def process_alive(pid):
    if os.name == "nt":
        listing = subprocess.run(
            ["tasklist", "/FI", f"PID eq {pid}", "/NH"], capture_output=True, text=True, check=False
        )
        return str(pid) in listing.stdout
    try:
        os.kill(pid, 0)
    except ProcessLookupError:
        return False
    except PermissionError:
        return True
    try:
        waited, _ = os.waitpid(pid, os.WNOHANG)
    except ChildProcessError:
        return True
    return waited == 0


def wait_until(condition, seconds=30):
    """Return whether the condition became true in time."""
    deadline = time.monotonic() + seconds
    while not condition() and time.monotonic() < deadline:
        time.sleep(0.05)
    return bool(condition())


class VulnerabilityTests(unittest.TestCase):
    CLEAN = '{"projects": [{"path": "app.csproj"}]}'
    VULNERABLE = """{"projects": [{"path": "app.csproj", "frameworks": [{"transitivePackages": [
        {"id": "Bad", "resolvedVersion": "1.0.0", "vulnerabilities": [{"severity": "High"}]}]}]}]}"""
    FAILED = '{"problems": [{"text": "Restore failed.", "level": "error"}]}'

    def scan(self, *results):
        """Run the check with the exit code and output of each scan, and return its error, its output and the number of scans."""
        results = [subprocess.CompletedProcess([], code, output) for code, output in results]
        error, printed = None, io.StringIO()
        with patch.object(check.subprocess, "run", side_effect=results) as run, \
             patch.object(check.time, "sleep"), contextlib.redirect_stdout(printed):
            try:
                check.check_vulnerabilities()
            except (SystemExit, subprocess.CalledProcessError) as caught:
                error = caught
        return error, printed.getvalue(), run.call_count

    def test_a_failed_scan_shows_its_output_and_is_tried_again(self):
        error, output, scans = self.scan((1, self.FAILED), (1, self.FAILED), (0, self.CLEAN))
        self.assertIsNone(error)
        self.assertEqual(2, output.count("Restore failed."))
        self.assertIn("Vulnerability scan passed", output)
        self.assertEqual(3, scans)

    def test_three_failed_scans_stop_the_check(self):
        error, output, scans = self.scan(*[(1, self.FAILED)] * 3)
        self.assertIsInstance(error, subprocess.CalledProcessError)
        self.assertEqual(3, output.count("Restore failed."))
        self.assertNotIn("passed", output)
        self.assertEqual(3, scans)

    def test_a_vulnerability_fails_without_another_scan(self):
        error, _, scans = self.scan((0, self.VULNERABLE))
        self.assertIn("app.csproj: Bad 1.0.0 (High)", str(error))
        self.assertEqual(1, scans)

    def test_an_incomplete_report_never_passes(self):
        for report in (self.FAILED, "{}", '{"projects": []}', self.CLEAN[:-1] + ', "problems": [{"text": "No source."}]}'):
            with self.subTest(report):
                error, output, _ = self.scan((0, report))
                self.assertIn("not complete", str(error))
                self.assertNotIn("passed", output)


class RunTests(unittest.TestCase):
    def test_run_succeeds_and_raises_on_non_zero_exit(self):
        check.run(sys.executable, "-c", "pass")
        with self.assertRaises(subprocess.CalledProcessError) as raised:
            check.run(sys.executable, "-c", "raise SystemExit(3)")
        self.assertEqual(3, raised.exception.returncode)

    def test_timeout_kills_the_whole_process_group(self):
        with tempfile.TemporaryDirectory() as directory:
            pid_file = Path(directory) / "grandchild.pid"
            started = time.monotonic()
            with self.assertRaises(SystemExit) as raised:
                check.run(sys.executable, "-c", GRANDCHILD_SCRIPT, str(pid_file), timeout=2)
            self.assertLess(time.monotonic() - started, 30)
            self.assertIn("timed out after 2s", str(raised.exception.code))
            grandchild = int(pid_file.read_text(encoding="utf-8"))
            self.assertTrue(wait_until(lambda: not process_alive(grandchild)), "The grandchild process survived the timeout.")

    def test_interrupt_kills_the_process_tree_and_propagates(self):
        process = Mock()
        process.wait.side_effect = KeyboardInterrupt
        with patch.object(check.subprocess, "Popen", return_value=process), \
             patch.object(check, "kill_process_tree") as kill_mock:
            with self.assertRaises(KeyboardInterrupt):
                check.run("dotnet", "run")

        kill_mock.assert_called_once_with(process)

    def test_kill_process_tree_tolerates_an_already_reaped_group(self):
        process = subprocess.Popen([sys.executable, "-c", "pass"], start_new_session=os.name != "nt")
        process.wait()
        check.kill_process_tree(process)
        self.assertEqual(0, process.returncode)

    def test_apicompat_tool_env_derives_dotnet_root_from_path_when_missing(self):
        with tempfile.TemporaryDirectory() as directory:
            dotnet_dir = Path(directory).resolve()
            dotnet_bin = dotnet_dir / ("dotnet.exe" if os.name == "nt" else "dotnet")
            dotnet_bin.write_text("", encoding="utf-8")
            with patch.object(apicompat.shutil, "which", return_value=str(dotnet_bin)):
                derived = apicompat.tool_env({"PATH": str(dotnet_dir)})
                self.assertEqual(str(dotnet_dir), derived["DOTNET_ROOT"])
                preserved = apicompat.tool_env({"PATH": str(dotnet_dir), "DOTNET_ROOT": "/custom/dotnet"})
                self.assertEqual("/custom/dotnet", preserved["DOTNET_ROOT"])


def python(code):
    return (sys.executable, "-c", code), None


class LaneTests(unittest.TestCase):
    def run_lanes(self, *lanes, cores=check.PARALLEL_CORES):
        """Run the lanes and return their output, and the error of a failed lane."""
        output, error = io.StringIO(), None
        with patch.object(check, "available_cores", return_value=cores), contextlib.redirect_stdout(output):
            try:
                check.run_lanes(*lanes)
            except (Exception, SystemExit) as raised:
                error = raised
        return output.getvalue(), error

    def test_lanes_run_at_the_same_time_only_with_enough_cores(self):
        with tempfile.TemporaryDirectory() as directory:
            def meet(own, other):
                # Each command waits for the other, so both can only pass together.
                return python(f"import pathlib, sys, time\nroot = pathlib.Path({directory!r})\n(root / '{own}').touch()\n"
                              f"end = time.monotonic() + LIMIT\nwhile not (root / '{other}').exists():\n"
                              "    time.sleep(0.05)\n    if time.monotonic() > end: sys.exit(7)".replace("LIMIT", limit))

            limit = "30"
            _, error = self.run_lanes([meet("a", "b")], [meet("b", "a")])
            self.assertIsNone(error)
            limit = "0.2"
            _, error = self.run_lanes([meet("c", "d")], [meet("d", "c")], cores=check.PARALLEL_CORES - 1)
            self.assertEqual(7, error.returncode)

    def test_the_first_failure_stops_the_other_lanes_and_shows_its_output(self):
        started = time.monotonic()
        output, error = self.run_lanes(
            [python("import time; time.sleep(60)"), python("print('ne' + 'ver')")],
            [python("for line in range(9): print('line', line)\nraise SystemExit(3)"), python("print('ne' + 'ver')")])
        self.assertLess(time.monotonic() - started, 30)
        self.assertEqual(3, error.returncode)
        self.assertIn("line 0", output)
        self.assertIn("[failed after", output)
        self.assertIn("[stopped after", output)
        self.assertNotIn("never", output)

    def test_a_passed_command_shows_only_its_last_lines(self):
        output, error = self.run_lanes([python("for line in range(9): print('line', line)")], [])
        self.assertIsNone(error)
        self.assertNotIn("line 5\n", output)
        self.assertIn("line 6\nline 7\nline 8\n", output)

    def test_a_passed_suite_names_its_skipped_tests_and_what_they_need(self):
        log = "\x1b[93m    Suite.{0} [SKIP]\n\x1b[37m      Install Node 26.\n"
        output, error = self.run_lanes([python(f"print({(log.format('First') + log.format('Second'))!r}, *range(9), sep='\\n')")])
        self.assertIsNone(error)
        self.assertIn("SKIPPED 2: Install Node 26.\n  Suite.First\n  Suite.Second\n", output)

    def test_a_timeout_in_a_lane_stops_the_run(self):
        _, error = self.run_lanes([((sys.executable, "-c", "import time; time.sleep(60)"), 1)])
        self.assertIsInstance(error, SystemExit)
        self.assertIn("timed out after 1s", str(error))


class ChangedTests(unittest.TestCase):
    def changed(self, *paths, is_dry_run=False):
        """Return the output, the commands before the suites, the lanes and the services of a change."""
        output, commands, lanes, needed = io.StringIO(), [], [], []
        with patch.object(affected, "changed_files", return_value=list(paths)), \
             patch.object(check, "run", side_effect=lambda *command, **_: commands.append(command)), \
             patch.object(check, "run_lanes", side_effect=lambda *found: lanes.extend(found)), \
             patch.object(check.services, "planned_services", side_effect=lambda names: needed.extend(names) or []), \
             contextlib.redirect_stdout(output):
            check.changed("base", is_dry_run)
        return output.getvalue(), commands, [[command for command, _ in lane] for lane in lanes], needed

    def test_dry_run_prints_the_selection_and_runs_nothing(self):
        output, commands, lanes, _ = self.changed("framework/Mcp/Any.cs", is_dry_run=True)
        self.assertIn("tests Mcp: Unit/Mcp, Feature/Mcp", output)
        self.assertEqual(([], []), (commands, lanes))

    def test_a_module_runs_architecture_and_its_filtered_suites(self):
        _, commands, (slow, fast), needed = self.changed("framework/Mcp/Any.cs")
        self.assertEqual([check.SECRETS, (sys.executable, "-B", affected.CODE_CHECK), check.RESTORE, check.BUILD], commands)
        self.assertEqual([], slow)
        self.assertEqual(["tests/Architecture", "tests/Unit", "tests/Feature"], [command[4] for command in fast])
        self.assertIn("Larasharp.Tests.Unit.Mcp.*", fast[1])
        self.assertEqual([], needed)

    def test_integration_gets_only_its_services_and_refuses_skipped_tests(self):
        _, _, (slow, _), needed = self.changed("tests/Integration/Filesystem/Any.cs")
        self.assertEqual(os.name != "nt", "-failSkips" in slow[0])
        self.assertIn("Larasharp.Tests.Integration.Filesystem.*", slow[0])
        self.assertEqual(["azure"], needed)

    def test_documentation_runs_no_suite(self):
        _, commands, lanes, _ = self.changed("docs/tenancy.md")
        self.assertEqual([check.SECRETS, (sys.executable, "-B", "tools/test_guide.py")], commands)
        self.assertEqual([], lanes)

    def test_an_unknown_path_runs_every_self_test_and_suite(self):
        _, commands, (slow, fast), needed = self.changed("unknown")
        self.assertEqual(list(check.SELF_TESTS), [command[2] for command in commands if command[0] == sys.executable])
        self.assertEqual(check.FAST_TEST_PROJECTS, tuple(command[4] for command in fast))
        self.assertTrue(all(len(command) == 5 for command in fast))
        self.assertNotIn("-namespace", slow[0])
        self.assertEqual(["postgres", "redis", "azure"], needed)


class SelfTestListTests(unittest.TestCase):
    def test_every_self_test_is_listed_and_ci_runs_the_list(self):
        found = {f"tools/{path.name}" for path in affected.ROOT.glob("tools/test_*.py")}
        self.assertEqual(found, set(check.SELF_TESTS))
        workflow = (affected.ROOT / ".github/workflows/ci.yml").read_text(encoding="utf-8")
        self.assertIn("run: python -B tools/check.py selftests\n", workflow)


if __name__ == "__main__":
    unittest.main()
