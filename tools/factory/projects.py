"""Inspect actual MSBuild items and restored NuGet metadata."""

import json
import re
import subprocess
import xml.etree.ElementTree as ET
from pathlib import Path

from proof import require


def output(root, *args):
    return json.loads(subprocess.check_output(["dotnet", *args], cwd=root))


# These package versions supply a license file or URL instead of an SPDX expression.
REVIEWED = {
    "Apache.Arrow/22.1.0": ("Apache-2.0", "mTdHWGsNCWpKyQxqyNcSS+q4BtBTSOUfhdG+Lwo6eAOznCLSwrZQ5VKtDG2G8VrUp1ul4DwWHefoBS1umjO/VQ=="),
    "dotenv.net/4.2.0": ("MIT", "3j0Vw0f8Hn0NQyXFqbURgNifPXL9hMLrNJ/f7+uOj8LGxlUdNCU5mErPa52UqHn8RocjUvMS/UnakCr4Fk8mMQ=="),
    "System.Security.Cryptography.ProtectedData/4.5.0": ("MIT", "wLBKzFnDCxP12VL9ANydSYhk59fC4cvOr9ypYQLPnAj48NQIhqnjdD2yhP8yEKyBJEjERWS9DisKL7rX5eU25Q=="),
}


def licenses(assets, allowed):
    for name, library in assets["libraries"].items():
        if library["type"] != "package":
            continue
        paths = [Path(folder) / library["path"] for folder in assets["packageFolders"]]
        directory = next((path for path in paths if path.is_dir()), None)
        require(directory, f"missing package {name}")
        manifest, = directory.glob("*.nuspec")
        license_node = ET.parse(manifest).find("./{*}metadata/{*}license")
        if license_node is not None and license_node.get("type") == "expression":
            require(license_node.text in allowed, f"unapproved license for {name}")
        else:
            license_id, checksum = REVIEWED.get(name, (None, None))
            require(license_id in allowed and library.get("sha512") == checksum, f"unverified license for {name}")


def package_version(value):
    version = value[1:-1] if value.startswith("[") and value.endswith("]") else value
    require(re.fullmatch(r"[0-9]+\.[0-9]+\.[0-9]+", version), f"expected a stable package version: {value}")
    return version


def evaluate(root, project, config, policy):
    data = output(root, "msbuild", project, "-getItem:ProjectReference,PackageReference",
                  "-getProperty:ProjectAssetsFile")
    items = data["Items"]
    actual = [Path(item["FullPath"]).resolve() for item in items["ProjectReference"]]
    expected = [root / name for name in config["references"]]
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
        version = package_version(packages[name])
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
    tool = "tools/release/Release.csproj"
    audit(report, expected - {root / tool})
    audit(output(root, "package", "list", "--project", tool, "--vulnerable", "--include-transitive",
                 "--no-restore", "--format", "json"), {(root / tool).resolve()})
    for project, config in projects.items():
        evaluate(root, project, config, policy)
