"""Exercise real Git hooks in a disposable repository with a recording gate."""

import shutil
import subprocess
import tempfile
import unittest
from pathlib import Path

SOURCE = Path(__file__).resolve().parents[1]
STUB = """from pathlib import Path
import os
import sys
if os.name == "posix":
    assert os.environ["PWD"] == str(Path.cwd())
data = Path("value").read_text()
print("gate", sys.argv[1], data)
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
        gate = self.repo / "tools/factory/gate.py"
        gate.parent.mkdir()
        gate.write_text(STUB)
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
        self.assertIn("gate precommit broken", log)
        self.assertEqual(self.value.read_text(), "fixed")
        self.assertEqual(self.command("git", "show", ":value"), "broken")
        self.command("git", "add", "value")
        self.command("git", "commit", "-m", "Fixed")

    def test_changed_gate_cannot_replace_accepted_gate(self):
        remote = self.repo / ".git/target.git"
        self.command("git", "init", "--bare", str(remote))
        self.command("git", "push", str(remote), "main")
        (self.repo / "tools/factory/gate.py").write_text("print('candidate gate')\n")
        self.value.write_text("broken")
        self.command("git", "add", ".")
        self.command("git", "commit", "-qm", "Change gate")
        log = self.command("git", "push", str(remote), "main", success=False)
        self.assertIn("gate verify broken", log)

    def test_dirty_push_uses_commit_and_blocks_a_failed_gate(self):
        remote = self.repo / ".git/target.git"
        self.command("git", "init", "--bare", str(remote))
        self.value.write_text("broken")
        self.command("git", "push", str(remote), "main")
        self.command("git", "add", "value")
        self.command("git", "-c", "core.hooksPath=.git/empty", "commit", "-qm", "Bad fixture")
        self.value.write_text("fixed")
        log = self.command("git", "push", str(remote), "main", success=False)
        self.assertIn("gate verify broken", log)
        self.assertEqual(self.value.read_text(), "fixed")


if __name__ == "__main__":
    unittest.main()
