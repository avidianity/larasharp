"""Verify Renovate dependency preparation picks the highest SemVer update per package."""

import contextlib
import io
import os
from pathlib import Path
import tempfile
import unittest
import xml.etree.ElementTree as ET

import dependencies


class DependencySelectionTests(unittest.TestCase):
    def test_picks_single_highest_semver_update_regardless_of_list_order(self):
        manifest = (
            "<Project>\n"
            "  <ItemGroup>\n"
            '    <PackageVersion Include="Example.Pkg" Version="1.2.0" />\n'
            "  </ItemGroup>\n"
            "</Project>\n"
        )
        report = {
            "repositories": {
                "local": {
                    "problems": [],
                    "packageFiles": {
                        "nuget": [
                            {
                                "packageFile": "Directory.Packages.props",
                                "deps": [
                                    {
                                        "depName": "Example.Pkg",
                                        "currentValue": "1.2.0",
                                        "updates": [
                                            {"newValue": "1.3.0", "updateType": "minor"},
                                            {"newValue": "1.2.10", "updateType": "patch"},
                                            {"newValue": "1.2.2", "updateType": "patch"},
                                            {"newValue": "1.3.0-rc.1", "updateType": "minor"},
                                            {"newValue": "2.0.0", "updateType": "major"},
                                        ],
                                    }
                                ],
                            }
                        ],
                        "dockerfile": [],
                    },
                }
            }
        }
        with tempfile.TemporaryDirectory() as directory:
            root = Path(directory)
            (root / "Directory.Packages.props").write_text(manifest, encoding="utf-8")
            output = io.StringIO()
            previous = Path.cwd()
            try:
                os.chdir(root)
                with contextlib.redirect_stdout(output):
                    dependencies.prepare(report)
            finally:
                os.chdir(previous)

            written = ET.parse(root / "Directory.Packages.props").find(".//PackageVersion").attrib["Version"]
            self.assertEqual("1.3.0", written)
            stdout = output.getvalue()
            self.assertIn("- Directory.Packages.props / Example.Pkg 1.2.0 to 1.3.0", stdout)
            self.assertNotIn("1.2.10", stdout)
            self.assertNotIn("1.2.2", stdout)
            self.assertNotIn("1.3.0-rc.1", stdout)
            self.assertIn("- Directory.Packages.props / Example.Pkg 1.2.0 to 2.0.0", stdout)


if __name__ == "__main__":
    unittest.main()
