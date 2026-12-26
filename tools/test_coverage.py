"""Check the per-module policy independently of the .NET test suite."""

import unittest
from contextlib import redirect_stdout
from io import StringIO
from pathlib import Path
import tempfile
from unittest.mock import patch

import coverage


class CoverageTests(unittest.TestCase):
    def setUp(self):
        self.enterContext(redirect_stdout(StringIO()))

    def test_exactly_ninety_fails_each_metric_independently(self):
        for index, metric in enumerate(("lines", "branches", "methods")):
            with self.subTest(metric=metric):
                counts = [91, 100] * 3
                counts[index * 2] = 90
                self.assertEqual([f"Example {metric} (90/100)"], coverage.check_module("Example", counts))

    def test_rounding_does_not_decide_the_result(self):
        self.assertEqual([], coverage.check_module("Example", [90001, 100000, 0, 0, 1, 1]))
        self.assertTrue(coverage.check_module("Example", [89999, 100000, 0, 0, 1, 1]))

    def test_missing_or_empty_modules_cannot_pass(self):
        with self.assertRaisesRegex(SystemExit, "Missing package coverage"):
            coverage.check({})
        empty = {name: {} for name in coverage.expected_assemblies()}
        with self.assertRaisesRegex(SystemExit, "Missing module"):
            coverage.check(empty)
        self.assertEqual(2, len(coverage.check_module("Example", [0] * 6)))

    def test_only_a_project_with_code_is_expected(self):
        with tempfile.TemporaryDirectory() as folder:
            project = Path(folder)
            generated = project / "obj" / "Debug"
            generated.mkdir(parents=True)
            (generated / "AssemblyInfo.cs").touch()
            self.assertFalse(coverage.has_code(project))
            (project / "Program.cs").touch()
            self.assertTrue(coverage.has_code(project))

    def test_shared_source_locations_preserve_every_branch(self):
        counts = [0] * 6
        for hits in [0, 3]:
            coverage.add_method(counts, {
                "Lines": {"12": hits},
                "Branches": [{"Line": 12, "Hits": hits}, {"Line": 12, "Hits": 0}],
            })
        self.assertEqual([1, 2, 1, 4, 1, 2], counts)

    def test_collect_uses_local_tool_manifest_and_merges_all_tiers(self):
        commands = []

        def fake_run(command, **_):
            commands.append(command)
            if "coverlet" in command:
                Path(command[command.index("--output") + 1]).write_text("{}", encoding="utf-8")

        with tempfile.TemporaryDirectory() as folder, \
             patch.object(coverage.subprocess, "run", side_effect=fake_run), \
             patch.object(coverage, "run_stoppable", side_effect=fake_run), \
             patch.object(coverage.shutil, "which", return_value="/usr/bin/dotnet"):
            self.assertEqual({}, coverage.collect(Path(folder)))

        self.assertEqual(["dotnet", "tool", "restore"], commands[0])
        coverlet_calls = commands[2:]
        self.assertEqual(len(coverage.TEST_ASSEMBLIES), len(coverlet_calls))
        self.assertNotIn("--merge-with", coverlet_calls[0])
        self.assertNotIn("tools/services.py", coverlet_calls[0])
        for cmd in coverlet_calls[1:]:
            self.assertIn("--merge-with", cmd)
            self.assertIn("[Larasharp.Tests.*]*", cmd)
        self.assertIn("tools/services.py", coverlet_calls[-1])


if __name__ == "__main__":
    unittest.main()
