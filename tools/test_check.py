"""Unit tests for the local and CI verification runner."""

import os
from pathlib import Path
import subprocess
import sys
import tempfile
import time
import unittest
from unittest.mock import Mock, patch

import apicompat
import check

GRANDCHILD_SCRIPT = """
import subprocess
import sys
import time

grandchild = subprocess.Popen([sys.executable, "-c", "import time; time.sleep(60)"])
with open(sys.argv[1], "w", encoding="utf-8") as handle:
    handle.write(str(grandchild.pid))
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
            deadline = time.monotonic() + 10
            while process_alive(grandchild) and time.monotonic() < deadline:
                time.sleep(0.1)
            self.assertFalse(process_alive(grandchild), "The grandchild process survived the timeout.")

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


if __name__ == "__main__":
    unittest.main()
