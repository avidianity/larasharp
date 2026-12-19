"""Evidence from the Factory ledger and xUnit's JUnit writer."""

import re
import xml.etree.ElementTree as ET

from ledger import parse_ledger_files


def require(condition, message):
    if not condition:
        raise ValueError(message)


def requirements(files, catalog):
    milestones, units, _ = parse_ledger_files(files)
    for row in milestones.values():
        require(row[4].removeprefix("PASS ").split(":")[0] in catalog, "unknown milestone check")
    cases = set()
    for unit, _, status, _, check, _ in units.values():
        require(re.fullmatch(r"LS-[0-9]{3,}", unit), f"invalid unit {unit}")
        if status in ("removed", "n/a"):
            continue
        if status != "verified":
            require(check in catalog, f"unknown check {check}")
            continue
        require(check.startswith("PASS suite: "), f"{unit} requires suite proof")
        for name in check.removeprefix("PASS suite: ").split(", "):
            require(re.fullmatch(unit + r"__[A-Za-z0-9_]+", name), f"invalid proof {name}")
            require(name not in cases, f"duplicate proof {name}")
            cases.add(name)
    return cases


def verify_junit_report(path, discovered, required):
    require(path.is_file() and not path.is_symlink(), f"invalid report {path}")
    require(path.stat().st_size <= 16 * 1024 * 1024, "oversized JUnit report")
    raw = path.read_text(encoding="utf-8")
    require("<!DOCTYPE" not in raw and "<!ENTITY" not in raw, "unsafe XML")
    root = ET.fromstring(raw)
    require(root.tag in ("testsuites", "testsuite"), "unexpected JUnit root")
    check_counts(root)
    names = [case.get("name") for case in root.iter("testcase")]
    require(names and all(names) and len(names) == len(set(names)), "empty or duplicate cases")
    require(sorted(names) == sorted(discovered), "test discovery differs from execution")
    short = [name.rsplit(".", 1)[-1] for name in names]
    for name in required:
        require(short.count(name) == 1, f"missing or ambiguous proof {name}")
    return set(names)


def check_counts(root):
    for suite in root.iter():
        if suite.tag in ("testsuite", "testsuites"):
            for field in ("failures", "errors", "disabled", "skipped"):
                require(suite.get(field, "0") == "0", f"suite reports {field}")
            require(int(suite.get("tests", "-1")) == len(list(suite.iter("testcase"))), "wrong count")
        require(suite.tag not in ("failure", "error", "skipped"), f"unexpected {suite.tag}")
