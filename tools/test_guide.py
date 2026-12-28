"""Check how the samples of the guides enter a new application."""

from pathlib import Path
import tempfile
import unittest

import verify_guide

PROVIDERS = "using A;\n\nclass Providers\n{\n    X[] All() =>\n    [\n        new First(),\n    ];\n}\n"
APPLICATION = "class Application\n{\n    static void Configure(IApp app)\n    {\n        // Nothing yet.\n    }\n\n    static void Other()\n    {\n    }\n}\n"


class GuideTests(unittest.TestCase):
    def test_every_sample_of_the_guides_names_its_file(self):
        for guide in (verify_guide.GUIDE, verify_guide.CELLS_GUIDE, verify_guide.FIRST_CELLS_GUIDE):
            self.assertTrue(verify_guide.code_files(guide.read_text(encoding="utf-8")), guide.name)

    def test_sql_registration_uses_the_documented_package_example(self):
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            (root / "app").mkdir()
            source = root / "app/SqlRegistration.cs"
            commands = []

            def run(*command):
                commands.append(command)
                if command[1] == "build":
                    self.assertIn("PackageSql.FindAll(DatabaseQueueServiceProvider.Package", source.read_text())

            verify_guide.verify_sql_registration(root, run, "1.0.0")
            self.assertEqual(("dotnet", "build", "app"), commands[-1])
            self.assertFalse(source.exists())

    def test_every_sample_names_its_file(self):
        self.assertEqual(
            [("app/One.cs", "class One;\n")],
            verify_guide.code_files("Write `app/One.cs`:\n\n```csharp\nclass One;\n```\n\n```sh\nls\n```\n"))
        with self.assertRaisesRegex(SystemExit, "must name its file: 'Write this:'"):
            verify_guide.code_files("Write this:\n\n```csharp\nclass One;\n```\n")

    def test_commands_keep_their_order(self):
        self.assertEqual(["one", "two", "three"], verify_guide.commands("```sh\none\ntwo\n```\ntext\n```sh\nthree\n```\n"))

    def test_the_reader_dates_the_migrations_of_the_cells_guide(self):
        text = verify_guide.FIRST_CELLS_GUIDE.read_text(encoding="utf-8")
        self.assertEqual(["create_notes.sql", "add_pinned_to_notes.sql"], [name for _, name, _ in verify_guide.migrations(text)])
        self.assertNotRegex(text, r"\d{14}_")

    def test_a_migration_sorts_after_a_later_one(self):
        with tempfile.TemporaryDirectory() as directory:
            folder = Path(directory)
            self.assertRegex(verify_guide.next_stamp(folder), r"^20\d{12}$")
            (folder / "20991231235959_create_revoked_tokens.sql").touch()
            self.assertEqual("21000101000000", verify_guide.next_stamp(folder))

    def test_list_entry_joins_the_existing_list(self):
        merged = verify_guide.merge(PROVIDERS, "using B;\n\nnew Second(),\n")
        self.assertTrue(merged.startswith("using B;\nusing A;\n"))
        self.assertIn("        new First(),\n        new Second(),\n    ];\n", merged)

    def test_method_replaces_only_the_same_method(self):
        merged = verify_guide.merge(APPLICATION, "static void Configure(IApp app)\n{\n    app.Use();\n}\n")
        self.assertIn("    static void Configure(IApp app)\n    {\n        app.Use();\n    }\n\n    static void Other()\n", merged)
        self.assertNotIn("Nothing yet", merged)
        with self.assertRaisesRegex(SystemExit, "no place for this sample"):
            verify_guide.merge(APPLICATION, "static void Missing()\n{\n}\n")

    def test_whole_files_get_the_name_of_the_application(self):
        with tempfile.TemporaryDirectory() as directory:
            app = Path(directory) / "Shop"
            verify_guide.write_samples(app, "In `app/New/One.cs`:\n\n```csharp\nusing A;\n\nnamespace MyApp.App.New;\n```\n")
            self.assertEqual("using A;\n\nnamespace Shop.App.New;\n", (app / "app/New/One.cs").read_text(encoding="utf-8"))


if __name__ == "__main__":
    unittest.main()
