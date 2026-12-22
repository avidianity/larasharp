"""Check the mutation runner and per-module scoring independently of Stryker."""

from contextlib import redirect_stdout
from decimal import Decimal
from io import StringIO
from pathlib import Path
import unittest

import mutation


class MutationTests(unittest.TestCase):
    def setUp(self):
        self.enterContext(redirect_stdout(StringIO()))

    def test_groups_framework_and_application_files_by_module(self):
        root = Path("/repo")
        self.assertEqual("Authorization", mutation.module_name("/repo/framework/Authorization/Access.cs", root))
        self.assertEqual("Queue", mutation.module_name("/repo/framework/Queue/Workers/JobRunner.cs", root))
        self.assertEqual("Application", mutation.module_name("/repo/app/Program.cs", root))
        self.assertEqual("Application", mutation.module_name("/repo/routes/ApiRoutes.cs", root))

    def test_counts_detected_and_undetected_mutants_and_ignores_skipped(self):
        report = {
            "files": {
                "/repo/framework/Authorization/Access.cs": {
                    "mutants": [
                        {"status": "Killed"},
                        {"status": "Timeout"},
                        {"status": "Survived"},
                        {"status": "NoCoverage"},
                        {"status": "Ignored"},
                        {"status": "CompileError"},
                        {"status": "Pending"},
                    ]
                }
            }
        }
        groups = mutation.breakdown(report, Path("/repo"))
        self.assertEqual([1, 1, 1, 1], groups["Authorization"])
        self.assertEqual(Decimal("50"), mutation.score_percent(groups["Authorization"]))

    def test_enforces_min_score_without_rounding_lenience(self):
        report = {
            "files": {
                "/repo/framework/Support/Money.cs": {
                    "mutants": [{"status": "Killed"}] * 799 + [{"status": "Survived"}] * 201
                }
            }
        }
        with self.assertRaisesRegex(SystemExit, "Support"):
            mutation.check(report, min_score=Decimal("80"), root=Path("/repo"))
        mutation.check(report, min_score=Decimal("79.9"), root=Path("/repo"))

    def test_rejects_empty_reports_unless_incremental(self):
        with self.assertRaisesRegex(SystemExit, "Invalid Stryker"):
            mutation.check({})
        with self.assertRaisesRegex(SystemExit, "No testable mutants"):
            mutation.check({"files": {}})
        mutation.check({"files": {}}, allow_empty=True)

    def test_builds_fast_and_full_stryker_commands(self):
        fast_args = mutation.parse_args(["--fast", "--module", "Authorization", "--since", "origin/main", "--concurrency", "2"])
        fast_cmd = mutation.build_command(Path("/tmp/out"), fast_args)
        self.assertEqual(["dotnet", "tool", "run", "dotnet-stryker", "--"], fast_cmd[:5])
        self.assertIn("--project", fast_cmd)
        self.assertIn("Larasharp.Authorization.csproj", fast_cmd)
        self.assertIn("--since:origin/main", fast_cmd)
        self.assertIn("--test-case-filter", fast_cmd)
        self.assertIn("--concurrency", fast_cmd)

        multi_args = mutation.parse_args(["--fast", "--module", "Authorization", "--module", "Hashing"])
        multi_cmd = mutation.build_command(Path("/tmp/out"), multi_args)
        self.assertNotIn("--project", multi_cmd)
        self.assertIn("**/Authorization/**/*.cs", multi_cmd)
        self.assertIn("**/Hashing/**/*.cs", multi_cmd)

        full_args = mutation.parse_args(["--mutate", "**/Support/Money.cs"])
        full_cmd = mutation.build_command(Path("/tmp/out"), full_args)
        self.assertIn("tools/services.py", full_cmd)
        self.assertIn("dotnet-stryker", full_cmd)
        self.assertIn("**/Support/Money.cs", full_cmd)
        self.assertNotIn("--test-case-filter", full_cmd)


if __name__ == "__main__":
    unittest.main()
