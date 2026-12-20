"""Measure the full application and framework suite, excluding SDK-generated files."""

from collections import defaultdict
from pathlib import Path
import os
import re
import shutil
import subprocess
import sys
import tempfile
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]
VERSION = "10.1.1"


def collect(folder):
    subprocess.run(["dotnet", "tool", "install", "coverlet.console", "--version", VERSION,
                    "--tool-path", folder], check=True)
    subprocess.run(["dotnet", "build", "-p:RestoreLockedMode=true"], check=True)
    runner = folder / ("coverlet.exe" if os.name == "nt" else "coverlet")
    assembly = "tests/bin/Debug/net11.0/Larasharp.Tests.dll"
    report = folder / "coverage.xml"
    subprocess.run([sys.executable, "-B", "tools/services.py", runner, assembly,
                    "--target", shutil.which("dotnet"), "--targetargs", assembly,
                    "--include", "[Larasharp.*]*", "--exclude-by-file", "**/obj/**",
                    "--format", "cobertura", "--output", report], check=True)
    return ET.parse(report).getroot()


def breakdown(report):
    groups = defaultdict(lambda: [0, 0, 0, 0])
    for item in report.iter("class"):
        path = Path(item.attrib["filename"])
        name = path.parts[1] if path.parts[0] == "framework" else "Application"
        counts = groups[name]
        for line in item.findall("lines/line"):
            counts[0] += int(line.attrib["hits"]) > 0
            counts[1] += 1
            match = re.search(r"\((\d+)/(\d+)\)", line.get("condition-coverage", ""))
            if match:
                counts[2] += int(match[1])
                counts[3] += int(match[2])
    return groups


def check(report):
    groups = breakdown(report)
    for name, (hits, lines, taken, branches) in sorted(groups.items()):
        rate = f"{taken / branches:.2%}" if branches else "n/a"
        print(f"{name:24} lines {hits / lines:.2%}  branches {rate}")
    if {p.get("name") for p in report.iter("package")} != {"Larasharp.App", "Larasharp.Framework"}:
        sys.exit("Missing application or framework coverage.")
    if float(report.attrib["line-rate"]) < .90 or float(report.attrib["branch-rate"]) < .80:
        sys.exit("Coverage requires 90% of lines and 80% of branches.")


if __name__ == "__main__":
    os.chdir(ROOT)
    with tempfile.TemporaryDirectory() as directory:
        check(collect(Path(directory)))
