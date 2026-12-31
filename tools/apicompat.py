"""Check public API compatibility of packed Larasharp packages against NuGet.org releases."""

import argparse
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
from urllib.error import HTTPError
from urllib.request import urlopen

from verify_packages import default_version

ROOT = Path(__file__).resolve().parents[1]
TOOL_PACKAGE = "Microsoft.DotNet.ApiCompat.Tool"
TOOL_VERSION = "11.0.101"
NUGET_FLAT = "https://api.nuget.org/v3-flatcontainer"


def parse_args(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--feed", type=Path, required=True, help="Directory containing newly packed .nupkg files")
    parser.add_argument("--version", default=default_version(), help="Candidate package version")
    return parser.parse_args(argv)


def latest_published_version(package_id):
    lower = package_id.lower()
    url = f"{NUGET_FLAT}/{lower}/index.json"
    try:
        with urlopen(url, timeout=30) as response:
            versions = json.loads(response.read().decode("utf-8")).get("versions", [])
    except HTTPError as error:
        if error.code == 404:
            return None
        raise
    stable = [version for version in versions if "-" not in version]
    return stable[-1] if stable else (versions[-1] if versions else None)


def download_package(package_id, version, destination):
    lower = package_id.lower()
    ver_lower = version.lower()
    url = f"{NUGET_FLAT}/{lower}/{ver_lower}/{lower}.{ver_lower}.nupkg"
    target = destination / f"{package_id}.{version}.nupkg"
    with urlopen(url, timeout=60) as response:
        target.write_bytes(response.read())
    return target


def tool_env(base_env=None):
    env = dict(os.environ if base_env is None else base_env)
    if env.get("DOTNET_ROOT"):
        return env
    dotnet = shutil.which("dotnet", path=env.get("PATH"))
    if dotnet:
        env["DOTNET_ROOT"] = str(Path(dotnet).resolve().parent)
    return env


def main(argv=None):
    args = parse_args(argv)
    libraries = sorted(project.stem for project in (ROOT / "framework").glob("*/*.csproj"))
    with tempfile.TemporaryDirectory(prefix="larasharp-apicompat-") as directory:
        scratch = Path(directory).resolve()
        baselines = []
        for package_id in libraries:
            published = latest_published_version(package_id)
            if published is None:
                print(f"Skipping {package_id}: not yet published on NuGet.org.")
                continue
            baseline = download_package(package_id, published, scratch)
            candidate = args.feed / f"{package_id}.{args.version}.nupkg"
            if not candidate.is_file():
                sys.exit(f"Missing candidate package {candidate}.")
            baselines.append((package_id, published, baseline, candidate))

        if not baselines:
            print("No published baseline packages found on NuGet.org; API compatibility check skipped for initial release.")
            return

        tool_dir = scratch / "tool"
        subprocess.run([
            "dotnet", "tool", "install", TOOL_PACKAGE, "--version", TOOL_VERSION, "--tool-path", str(tool_dir),
        ], check=True)
        apicompat = tool_dir / ("apicompat.exe" if os.name == "nt" else "apicompat")
        run_env = tool_env()
        for package_id, published, baseline, candidate in baselines:
            print(f"Checking API compatibility for {package_id} ({published} -> {args.version})...")
            subprocess.run([
                str(apicompat), "package", str(candidate), "--baseline-package", str(baseline),
            ], check=True, env=run_env)
        print(f"API compatibility passed for {len(baselines)} published packages.")


if __name__ == "__main__":
    main()
