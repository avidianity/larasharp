"""Verify verify_packages derives its default version from Larasharp.Installer.csproj."""

from pathlib import Path
import tempfile
import unittest
import xml.etree.ElementTree as ET

import apicompat
import verify_cells
import verify_packages


class DefaultVersionTests(unittest.TestCase):
    def test_default_version_matches_installer_csproj(self):
        expected = ET.parse(verify_packages.INSTALLER_PROJECT).findtext("./PropertyGroup/VersionPrefix").strip()
        self.assertEqual(expected, verify_packages.default_version())
        self.assertEqual(expected, verify_packages.parse_args([]).version)
        self.assertEqual(expected, verify_cells.parse_args([]).version)
        self.assertEqual(expected, apicompat.parse_args(["--feed", "."]).version)

    def test_default_version_reads_custom_project_and_rejects_missing_prefix(self):
        with tempfile.TemporaryDirectory() as directory:
            project = Path(directory) / "Installer.csproj"
            project.write_text("<Project><PropertyGroup><VersionPrefix> 1.9.3 </VersionPrefix></PropertyGroup></Project>", encoding="utf-8")
            self.assertEqual("1.9.3", verify_packages.default_version(project))

            missing = Path(directory) / "Missing.csproj"
            missing.write_text("<Project><PropertyGroup /></Project>", encoding="utf-8")
            with self.assertRaises(SystemExit):
                verify_packages.default_version(missing)


if __name__ == "__main__":
    unittest.main()
