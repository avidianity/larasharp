"""Exercise disposable projects and reports without changing the checkout."""

import json
import shutil
import tempfile
import unittest
from pathlib import Path

from gate import HERE, RUNTIME, TEST, check_source, ledger, overlay_runtime, run, suite
from projects import audit, evaluate, licenses, package_version
from proof import verify_junit_report
from risk import approval, classify, violations

POLICY = json.loads((HERE / "policy.json").read_bytes())
NAME = "LS-007__health"
FACT = "    [Fact]\n    public void Extra() { Assert.True(true); }\n"


class RiskTests(unittest.TestCase):
    def test_addition_and_mixed_change(self):
        body = "class Tests\n{\n    [Fact]\n    public void Old() { Check(); }\n"
        changes = [("tests/Tests.cs", body + "}", body + FACT + "}")]
        self.assertEqual(classify(POLICY, changes, set())[0], "elevated")
        changes.append(("database/migrations/First.cs", "", "schema"))
        self.assertEqual(classify(POLICY, changes, set())[0], "critical")

    def test_protected_changes(self):
        for path in ("tools/factory/policy.json", "tests/Fixture.cs", "tests/Tests.cs"):
            self.assertEqual(classify(POLICY, [(path, FACT, "")], set())[0], "critical")
        self.assertEqual(classify(POLICY, [], {NAME})[0], "critical")

    def test_approval_expires(self):
        for actor, base, head in (("agent", "a", "b"), ("human", "old", "b"), ("human", "a", "old")):
            self.assertEqual(approval("critical", "a", "b", (actor, base, head)), "human approval required")
        self.assertEqual(approval("critical", "a", "b", ("human", "a", "b")), "owner approved")

    def test_source_rules(self):
        clock = "System.DateTimeOffset . UtcNow"
        env = 'Environment.GetEnvironmentVariable("KEY")'
        for source in (clock, env, "TimeProvider.System"):
            self.assertTrue(list(violations("app/App.cs", source)))
        self.assertFalse(list(violations("framework/Support/Clock.cs", clock)))
        self.assertFalse(list(violations("framework/Configuration/Config.cs", env)))


class DisposableTests(unittest.TestCase):
    def setUp(self):
        folder = tempfile.TemporaryDirectory()
        self.addCleanup(folder.cleanup)
        self.root = Path(folder.name).resolve()

    def test_package_version_syntax(self):
        self.assertEqual(package_version("[3.6.0]"), "3.6.0")
        for invalid in ("3.6.0", "[3.6.0,)", "3.*", "[3.6.0", "3.6.0-preview"):
            with self.assertRaises(ValueError):
                package_version(invalid)

    def test_overlay_keeps_accepted_locks_and_replaces_sources(self):
        clean = self.root / "accepted"
        for name in RUNTIME:
            (clean / name).mkdir(parents=True)
            (self.root / name).mkdir()
        for folder, value in ((clean, "original"), (self.root, "candidate")):
            (folder / "app/packages.lock.json").write_text(value)
            (folder / "app/Program.cs").write_text(value)
        overlay_runtime(self.root, clean)
        self.assertEqual((clean / "app/packages.lock.json").read_text(), "original")
        self.assertEqual((clean / "app/Program.cs").read_text(), "candidate")

    def test_source_boundaries(self):
        for name in ("app", "framework", "routes", "config"):
            source = self.root / name / "Clock.cs"
            source.parent.mkdir()
            source.write_text("DateTime.UtcNow")
            with self.assertRaisesRegex(ValueError, "platform clock"):
                check_source(self.root)
            source.write_text("Environment.GetEnvironmentVariables()")
            with self.assertRaisesRegex(ValueError, "through configuration"):
                check_source(self.root)
            source.unlink()

    def report(self, names, content=""):
        path = self.root / "report.xml"
        cases = "".join(f'<testcase name="{name}">{content}</testcase>' for name in names)
        path.write_text(f'<testsuite tests="{len(names)}">{cases}</testsuite>', encoding="utf-8")
        return path

    def test_exact_cases(self):
        for names in ([], ["LS-070__health"], [NAME, NAME], ["Other." + NAME, NAME]):
            with self.assertRaises(ValueError):
                verify_junit_report(self.report(names), names, {NAME})
        for tag in ("skipped", "failure", "error"):
            with self.assertRaises(ValueError):
                verify_junit_report(self.report([NAME], f"<{tag}/>"), [NAME], {NAME})

    def test_missing_discovery_or_proof(self):
        for discovery, required in (([NAME, "Other"], {NAME}), ([NAME], {NAME, "LS-007__other"})):
            with self.assertRaises(ValueError):
                verify_junit_report(self.report([NAME]), discovery, required)

    def test_transitive_license_and_vulnerability(self):
        (self.root / "bad.nuspec").write_text(
            '<package><metadata><license type="expression">GPL-3.0-only</license></metadata></package>')
        assets = {"libraries": {"bad": {"type": "package", "path": "."}}, "packageFolders": [self.root]}
        with self.assertRaisesRegex(ValueError, "license"):
            licenses(assets, POLICY["licenses"])
        project = {"path": str(self.root), "frameworks": [{"transitivePackages": [{}]}]}
        with self.assertRaisesRegex(ValueError, "vulnerable"):
            audit({"sources": ["feed"], "projects": [project]}, {self.root})

    def test_evaluated_import(self):
        project = self.root / "Sample.csproj"
        project.write_text('<Project Sdk="Microsoft.NET.Sdk" />')
        (self.root / "Directory.Build.props").write_text(
            '<Project><ItemGroup><ProjectReference Include="Bad.csproj" /></ItemGroup></Project>')
        with self.assertRaisesRegex(ValueError, "forbidden project"):
            evaluate(self.root, project.name, {"references": []}, POLICY)

    def test_real_display_name_and_ledger(self):
        if Path("bootstrap").exists():
            shutil.copytree("bootstrap", self.root / "bootstrap")
        for name in (*RUNTIME, "tests", "contract"):
            shutil.copytree(name, self.root / name, ignore=shutil.ignore_patterns("bin", "obj"))
        for name in ("Larasharp.slnx", ".env.example", "global.json", "Directory.Build.props", "Directory.Packages.props"):
            shutil.copy(name, self.root)
        project = (self.root / TEST).parent
        (project / "Proof.cs").write_text(
            'using Xunit; namespace Larasharp.Tests; public sealed class Proof { [Fact(DisplayName = "' + NAME +
            '")] public void Health() { Assert.NotEmpty(typeof(Proof).Name); } }')
        work = self.root / "work"
        (work / "units").mkdir(parents=True)
        header = "# Work\n\n| ID | Outcome | Done when | Status | Check |\n| --- | --- | --- | --- | --- |\n"
        (work / "done.md").write_text(header)
        (work / "ledger.md").write_text(header + "| M1 | Host | Case passes | active | suite |\n")
        (work / "notes.md").write_text("# Notes\n")
        (work / "units" / "proof.md").write_text(
            "# Units\n\n| Unit | Milestone | Status | Gaps | Check | Note |\n"
            "| --- | --- | --- | --- | --- | --- |\n"
            f"| LS-007 | M1 | verified | - | PASS suite: {NAME} | - |\n")
        run(self.root, "dotnet", "build", TEST, "-p:RestoreLockedMode=true")
        self.assertIn(NAME, suite(self.root, ledger(self.root, POLICY), fast=True))
