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


def _semver_key(version):
    core, _, prerelease = version.partition("-")
    major, minor, patch = (int(part) for part in core.split("."))
    if not prerelease:
        return (major, minor, patch, 1, ())
    identifiers = tuple((0, int(part)) if part.isdigit() else (1, part) for part in prerelease.split("."))
    return (major, minor, patch, 0, identifiers)


def _is_candidate(package, update):
    return package is not None and update["updateType"] in {"patch", "minor"}


def _highest_target(key, updates):
    targets = []
    for update in updates:
        target = update.get("newDigest") or update["newValue"]
        if not SEMVER.match(target):
            raise ValueError(f"Invalid version {target} for {key}")
        targets.append(target)
    return max(targets, key=_semver_key)


def _validate_dep(dep, package):
    key = dep["depName"]
    if dep.get("warnings") or dep.get("skipReason"):
        raise ValueError(f"Failed lookup for {key}")
    if package is not None and package.attrib["Version"] != dep["currentValue"]:
        raise ValueError(f"Stale report for {key}")
    return key


def classify(name, dep, package, candidates, review):
    key = _validate_dep(dep, package)
    auto = []
    for update in dep["updates"]:
        if _is_candidate(package, update):
            auto.append(update)
        else:
            target = update.get("newDigest") or update["newValue"]
            review.append(f"- {name} / {key} {dep['currentValue']} to {target}")
    if auto:
        chosen = _highest_target(key, auto)
        package.set("Version", chosen)
        candidates.append(f"- {name} / {key} {dep['currentValue']} to {chosen}")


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
