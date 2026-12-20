"""Prepare a disposable weekly verification run from Renovate's local report."""

import json
from pathlib import Path
import re
import sys
import xml.etree.ElementTree as ET

MANIFEST = Path("Directory.Packages.props")
SEMVER = re.compile(r"^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$")


def dependencies(repo):
    if repo["problems"]:
        raise ValueError("Renovate reported repository problems")
    files = repo["packageFiles"]
    for source in files["nuget"] + files["dockerfile"]:
        name = source["packageFile"]
        if name in {MANIFEST.name, "global.json", "Dockerfile"}:
            for dep in source["deps"]:
                yield name, dep


def classify(name, dep, package, candidates, review):
    key = dep["depName"]
    if dep.get("warnings") or dep.get("skipReason"):
        raise ValueError(f"Failed lookup for {key}")
    if package is not None and package.attrib["Version"] != dep["currentValue"]:
        raise ValueError(f"Stale report for {key}")
    for update in dep["updates"]:
        target = update.get("newDigest") or update["newValue"]
        line = f"- {name} / {key} {dep['currentValue']} to {target}"
        if package is not None and update["updateType"] in {"patch", "minor"}:
            if not SEMVER.match(target):
                raise ValueError(f"Invalid version {target} for {key}")
            package.set("Version", target)
            candidates.append(line)
        else:
            review.append(line)


def prepare(report):
    tree = ET.parse(MANIFEST)
    packages = {p.attrib["Include"]: p for p in tree.iter("PackageVersion")}
    candidates = []
    review = []
    for name, dep in dependencies(report["repositories"]["local"]):
        package = packages.pop(dep["depName"]) if name == MANIFEST.name else None
        classify(name, dep, package, candidates, review)
    if packages:
        raise ValueError("Incomplete central package report")
    if candidates:
        tree.write(MANIFEST, encoding="utf-8")
    print("## NuGet candidates for verification", *sorted(candidates or ["None"]), sep="\n")
    print("\n## Manual review", *sorted(review or ["None"]), sep="\n")


if __name__ == "__main__":
    prepare(json.loads(Path(sys.argv[1]).read_bytes()))
