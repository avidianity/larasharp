"""Inspect actual MSBuild items and restored NuGet metadata."""

import json
import subprocess
import xml.etree.ElementTree as ET
from pathlib import Path

from proof import require


def output(root, *args):
    return json.loads(subprocess.check_output(["dotnet", *args], cwd=root))


def licenses(assets, allowed):
    for name, library in assets["libraries"].items():
        if library["type"] != "package":
            continue
        paths = [Path(folder) / library["path"] for folder in assets["packageFolders"]]
        directory = next((path for path in paths if path.is_dir()), None)
        require(directory, f"missing package {name}")
        manifest, = directory.glob("*.nuspec")
        license_node = ET.parse(manifest).find("./{*}metadata/{*}license")
        require(license_node is not None and license_node.get("type") == "expression"
                and license_node.text in allowed, f"unapproved license for {name}")


def evaluate(root, project, config, policy):
    data = output(root, "msbuild", project, "-getItem:ProjectReference,PackageReference",
                  "-getProperty:ProjectAssetsFile")
    items = data["Items"]
    actual = [Path(item["FullPath"]).resolve() for item in items["ProjectReference"]]
    expected = [root / "src" / name / (name + ".csproj") for name in config["references"]]
    require(sorted(actual) == sorted(expected), f"{project}: forbidden project references {actual}")
    allowed = set(policy["packages"])
    if project.startswith("tests/"):
        allowed.update(policy["testPackages"])
    central = ET.parse(root / "Directory.Packages.props")
    packages = {item.get("Include"): item.get("Version") for item in central.iter("PackageVersion")}
    direct = [item["Identity"] for item in items["PackageReference"]]
    require(set(direct) <= allowed & packages.keys(), f"{project}: unlisted package reference {direct}")
    assets = json.loads(Path(data["Properties"]["ProjectAssetsFile"]).read_bytes())
    for name in direct:
        version = packages[name]
        require(f"{name}/{version}" in assets["libraries"], f"wrong version of {name}")
    licenses(assets, policy["licenses"])


def audit(report, expected):
    require(report.get("sources") and not report.get("logs"), "incomplete vulnerability audit")
    projects = report["projects"]
    require({Path(item["path"]).resolve() for item in projects} == expected, "incomplete project audit")
    for project in projects:
        require(not project.get("frameworks"), f"vulnerable packages in {project['path']}")


def check_projects(root, policy):
    projects = policy["projects"]
    expected = {root / project for project in projects}
    actual = {path for path in root.rglob("*.csproj") if not {"bin", "obj", ".git"} & set(path.relative_to(root).parts)}
    require(actual == expected, f"unexpected project layout {actual ^ expected}")
    report = output(root, "package", "list", "--vulnerable", "--include-transitive",
                    "--no-restore", "--format", "json")
    audit(report, expected)
    for project, config in projects.items():
        evaluate(root, project, config, policy)
