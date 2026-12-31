"""Check the rules that select the tests of a change."""

from pathlib import Path
import re
import subprocess
import tempfile
import unittest

import affected
import check

REPOSITORY = affected.Repository()
DOCUMENT_NAMES = {path.name for path in (affected.ROOT / "docs").rglob("*") if path.is_file()} | {"AGENTS.md", "README.md", "SECURITY.md"}


def hidden_reads(source):
    """Return the parts of a C# test that can read a document without its full name, so that the selection cannot find it."""
    source = "\n".join(line for line in source.splitlines() if "docs" in line or ".md" in line)
    names = re.findall(r'"([^"\n]*\.md)"', source)
    folders = re.findall(r'\bPath\.\w+\([^;\n]*"(?:[^"\n]*/)?docs/?"(?!\s*,\s*"[^"{\n]+")', source)
    folders += re.findall(r'\b(?:File|Directory)\w*\W[^;\n]*"(?:[^"\n]*/)?docs/?"\s*[,)+]', re.sub(r'"docs/?",\s*"[^"{\n]+"', '""', source))
    parts = re.findall(r'"(?:[^"\n]*/)?docs/[^"\s]*\{[^"\n]*"', source)
    return [name for name in names if name.rpartition("/")[2] not in DOCUMENT_NAMES] + folders + parts


def folders(*paths):
    return set(affected.select(paths, REPOSITORY).folders)


class RuleTests(unittest.TestCase):
    """These tests fail when a new module or test folder needs a rule."""

    def test_every_module_has_a_test_folder(self):
        owned = {module for folder in REPOSITORY.folders for module in REPOSITORY.owners(folder)}
        self.assertEqual(set(), REPOSITORY.modules.keys() - owned, "Add a test folder or an entry in OWNERS.")

    def test_every_test_folder_has_an_owner(self):
        self.assertEqual([], [folder for folder in REPOSITORY.folders if not REPOSITORY.owners(folder)],
                         "Name the folder like its module or add it to OWNERS.")

    def test_every_owner_exists(self):
        names = {folder.split("/")[1] for folder in REPOSITORY.folders}
        self.assertLessEqual(affected.OWNERS.keys(), names)
        self.assertLessEqual({module for modules in affected.OWNERS.values() for module in modules}, REPOSITORY.modules.keys())

    def test_every_namespace_starts_with_its_folder(self):
        # The filters select namespaces, so a test in another namespace would never run.
        for folder in REPOSITORY.folders:
            expected = f"Larasharp.Tests.{folder.replace('/', '.')}"
            for namespace in re.findall(r"^namespace ([\w.]+)", REPOSITORY.sources[folder], re.M):
                self.assertTrue(f"{namespace}.".startswith(f"{expected}."), f"{namespace} is not in {expected}")

    def test_every_test_file_has_a_namespace_that_the_filters_select(self):
        for path in (affected.ROOT / "tests").glob("*/**/*.cs"):
            suite, *rest = path.relative_to(affected.ROOT / "tests").parts
            source = path.read_text(encoding="utf-8-sig")
            if suite in affected.SUITES and not {"bin", "obj"} & set(rest) and re.search(r"\[\w*(Fact|Theory)\b", source):
                expected = f"Larasharp.Tests.{suite}" + (rf"\.{re.escape(rest[0])}(\.\w+)*" if len(rest) > 1 else "")
                self.assertRegex(source, rf"(?m)^namespace {expected};", path)

    def test_only_the_unit_suite_has_tests_outside_a_folder(self):
        for suite in ("Feature", "Integration"):
            for path in (affected.ROOT / "tests" / suite).glob("*.cs"):
                self.assertNotRegex(path.read_text(encoding="utf-8"), r"\[\w*(Fact|Theory)\b", path.name)

    def test_every_suite_and_document_check_exists(self):
        projects = {path.parent.name for path in (affected.ROOT / "tests").glob("*/*.csproj")}
        self.assertEqual(projects - {"Support", "McpHost", "PackageAuthor"}, {"Architecture", *affected.SUITES})
        for document, script in affected.DOCUMENT_CHECKS.items():
            self.assertTrue((affected.ROOT / document).is_file())
            self.assertIn(script, check.SELF_TESTS)

    def test_every_document_that_a_tool_reads_has_a_check(self):
        tools = "\n".join(path.read_text(encoding="utf-8") for path in (affected.ROOT / "tools").glob("*.py"))
        self.assertEqual(affected.DOCUMENT_CHECKS.keys(), set(re.findall(r'\bROOT / "([^"]+\.md)"', tools)))

    def test_every_csharp_test_names_the_documents_that_it_reads(self):
        for path, source in REPOSITORY.test_files.items():
            with self.subTest(path):
                self.assertEqual([], hidden_reads(source), "Write the whole name of the document in one string, so that a change of it runs this test.")

    def test_a_document_without_its_full_name_is_found(self):
        for source in ('Path.Combine(root, "docs", name)', 'Path.Combine(root, "docs", $"{name}.md")', 'root + $"/docs/{name}.md"',
                       'Directory.GetFiles(Path.Combine(root, "docs"))', 'Directory.GetFiles(folder, "*.md")', 'File.ReadAllText(root + "/docs/" + name)',
                       'Path.Combine(root, "docs", "missing.md")', 'Read("docs/cells" + ".md")'):
            with self.subTest(source):
                self.assertNotEqual([], hidden_reads(source))
        for source in ('Path.Combine(root, "docs", "cells.md")', 'Read("docs/cells.md")', 'AddMcpServer("docs", configure)', 'PutAsync("docs/a.txt")'):
            with self.subTest(source):
                self.assertEqual([], hidden_reads(source))


class SelectionTests(unittest.TestCase):
    def test_a_module_selects_its_tests_and_those_of_its_dependents(self):
        selected = folders("framework/Queue/Any.cs")
        self.assertLessEqual({"Unit/Queue", "Unit/Queue.Redis", "Unit/Scheduling", "Integration/Queue"}, selected)
        self.assertNotIn("Unit/Filesystem", selected)

    def test_a_module_selects_the_tests_of_the_whole_application(self):
        self.assertLessEqual({"Integration/MultiServer", "Integration/Releases"}, folders("framework/Hashing/Any.cs"))

    def test_a_module_selects_tests_that_only_name_it(self):
        self.assertIn("Unit/Telemetry", folders("framework/Mail/Any.cs"))

    def test_a_module_selects_tests_that_only_name_a_module_that_depends_on_it(self):
        # These tests run code of the module, although neither their owner nor their source leads to it.
        for folder, modules in {
            "Integration/Database": ("Console", "Http", "OpenApi"),
            "Integration/Foundation": ("Events",),
            "Integration/Queue": ("Events",),
            "Integration/Scheduling": ("Events",),
            "Unit/Mcp": ("Broadcasting", "Filesystem", "Hashing", "Mail", "Notifications", "Process"),
            "Unit/Notifications": ("Console", "Scheduling"),
            "Unit/Queue": ("Logging",),
            "Unit/Testing": ("Scheduling",),
        }.items():
            for module in modules:
                with self.subTest(folder=folder, module=module):
                    self.assertIn(folder, folders(f"framework/{module}/Any.cs"))

    def test_a_module_selects_tests_that_use_it_through_shared_test_code(self):
        self.assertNotIn("Larasharp.Framework.Filesystem", REPOSITORY.sources["Feature/Tenancy"])
        self.assertIn("Feature/Tenancy", folders("framework/Filesystem/Any.cs"))

    def test_a_module_selects_tests_that_start_the_application_through_shared_test_code(self):
        self.assertNotRegex(REPOSITORY.sources["Integration/Tenancy"], r"\bLarasharp\.App\b")
        for driver in ("Broadcasting.Redis", "Cache.Database", "Database.Postgres", "Database.Sqlite", "Filesystem.Azure", "Queue.Database", "Queue.Redis"):
            with self.subTest(driver):
                self.assertIn("Integration/Tenancy", folders(f"framework/{driver}/Sql/any.sql"))

    def test_changed_code_always_checks_that_the_filters_find_every_test(self):
        for path in ("tests/Unit/Hashing/Any.cs", "tests/Architecture/Any.cs", "framework/Mcp/Any.cs"):
            self.assertEqual([affected.CODE_CHECK], affected.select([path], REPOSITORY).checks)
        self.assertIn(affected.CODE_CHECK, check.SELF_TESTS)

    def test_a_test_file_selects_its_folder_and_the_folders_that_use_it(self):
        self.assertEqual({"Unit/Process"}, folders("tests/Unit/Process/Any.cs"))
        self.assertEqual({"Unit/Hashing", "Unit/Testing"}, folders("tests/Unit/Hashing/Any.cs"))
        self.assertLessEqual({"Unit/Events", "Unit/Queue"}, folders("tests/Unit/Events/Any.cs"))

    def test_architecture_tests_select_no_folder(self):
        selection = affected.select(["tests/Architecture/Any.cs"], REPOSITORY)
        self.assertTrue(selection.runs_code)
        self.assertEqual({}, selection.folders)

    def test_unknown_paths_select_everything(self):
        for path in ("new-file", "framework/New/Any.cs", "framework/Any.cs", "tests/Unit/New/Any.cs", "tests/Unit/Any.cs",
                     "tests/Support/Core/Any.cs", "tests/Interop/Echo/package.json", "other/Unit/Queue/Any.cs", "app/Any.cs", "tools/check.py",
                     "framework/Queue/Larasharp.Queue.csproj", "framework/Queue/packages.lock.json", "global.json",
                     "Directory.Packages.props", ".github/workflows/ci.yml", "README.md.cs/x"):
            with self.subTest(path):
                selection = affected.select(["docs/services.md", path], REPOSITORY)
                self.assertIn(path, selection.everything)
                self.assertTrue(selection.runs_code)
                self.assertEqual([], affected.filters("Unit", selection, REPOSITORY))
        self.assertTrue(affected.select(None, REPOSITORY).everything)

    def test_documentation_selects_only_the_check_that_reads_it(self):
        selection = affected.select(["docs/tenancy.md", "docs/cells-guide.md", "README.md", "SECURITY.md"], REPOSITORY)
        self.assertFalse(selection.runs_code or selection.everything or selection.folders)
        self.assertEqual(["tools/test_guide.py"], selection.checks)
        self.assertEqual([], affected.select(["docs/services.md"], REPOSITORY).checks)

    def test_a_document_selects_the_tests_that_read_it(self):
        for document, folder in {"docs/cells-router.md": "Integration/Tenancy", "docs/broadcasting.md": "Unit/Broadcasting"}.items():
            with self.subTest(document):
                selection = affected.select([document], REPOSITORY)
                self.assertTrue(selection.runs_code)
                self.assertIsNone(selection.everything)
                self.assertEqual(f"reads {document}", selection.folders[folder])
        # The architecture tests run with every selection that runs code.
        selection = affected.select(["AGENTS.md"], REPOSITORY)
        self.assertEqual((True, {}), (selection.runs_code, selection.folders))

    def test_a_new_reader_of_a_document_needs_no_rule(self):
        files = {"tests/Unit/Hashing/New.cs": 'Path.Combine(root, "docs", "new.md")', "tests/Unit/Mail/Other.cs": '"docs/my-new.md"'}
        repository = affected.Repository()
        repository.test_files = files
        self.assertEqual({"Unit/Hashing", "Unit/Testing"}, set(affected.select(["docs/new.md"], repository).folders))
        repository.test_files = {"tests/Unit/New.cs": '"docs/new.md"'}
        self.assertIn("tests/Unit/New.cs", affected.select(["docs/new.md"], repository).everything)

    def test_filters_match_a_folder_and_not_its_drivers(self):
        selection = affected.Selection(folders={"Unit/Queue": "test"}, runs_code=True)
        self.assertEqual(
            ["-namespace", "Larasharp.Tests.Unit", "-namespace", "Larasharp.Tests.Unit.Queue",
             "-namespace", "Larasharp.Tests.Unit.Queue.*"],
            affected.filters("Unit", selection, REPOSITORY))
        self.assertIsNone(affected.filters("Integration", selection, REPOSITORY))

    def test_only_the_needed_services_are_named(self):
        self.assertEqual([], REPOSITORY.services(["Unit/Queue"]))
        self.assertEqual(["azure"], REPOSITORY.services(["Integration/Filesystem"]))
        self.assertEqual(["postgres"], REPOSITORY.services(["Integration/Database"]))
        self.assertEqual(["postgres", "redis", "azure"], REPOSITORY.services(REPOSITORY.folders))


class ChangedFilesTests(unittest.TestCase):
    def test_every_kind_of_change_since_the_merge_base_is_found(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)

            def git(*args):
                subprocess.run(["git", "-c", "user.name=Test", "-c", "user.email=test@example.invalid", "-c",
                                "commit.gpgsign=false", "-c", "core.hooksPath=none", *args],
                               cwd=root, check=True, capture_output=True)

            git("init", "-q", "-b", "main")
            for name in ("moved", "staged", "unstaged", "restored", "deleted", "same"):
                (root / name).write_text(f"{name}\n" * 9)
            git("add", ".")
            git("commit", "-qm", "First")
            git("checkout", "-qb", "topic")
            git("mv", "moved", "new name")
            git("commit", "-qm", "Move")
            git("checkout", "-q", "main")
            (root / "upstream").write_text("other")
            git("add", ".")
            git("commit", "-qm", "Upstream")
            git("checkout", "-q", "topic")
            for name in ("staged", "restored"):
                (root / name).write_text("changed")
            git("add", ".")
            # The index still holds the change that the working tree no longer has.
            (root / "restored").write_text("restored\n" * 9)
            (root / "unstaged").write_text("changed")
            (root / "deleted").unlink()
            (root / "untracked é").write_text("new")
            self.assertEqual(
                ["deleted", "moved", "new name", "restored", "staged", "unstaged", "untracked é"],
                affected.changed_files("main", root))
            self.assertIsNone(affected.changed_files("missing", root))


if __name__ == "__main__":
    unittest.main()
