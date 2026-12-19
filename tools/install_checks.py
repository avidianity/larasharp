"""Install verified Linux CI tools into a job-local directory."""

import hashlib
import io
import os
from pathlib import Path
import tarfile
from urllib.request import urlopen

TOOLS = {
    "gitleaks": (
        "gitleaks/gitleaks/releases/download/v8.30.1/gitleaks_8.30.1_linux_x64.tar.gz",
        "551f6fc83ea457d62a0d98237cbad105af8d557003051f41f3e7ca7b3f2470eb",
    ),
    "codeint": (
        "avidianity/codeint/releases/download/v0.14.0/codeint-x86_64-unknown-linux-musl.tar.gz",
        "ad1164a3c2b1a5690045ab08ec777a5c8aaa44b9e2104248b97a36f22707c5a1",
    ),
    "lefthook": (
        "evilmartians/lefthook/releases/download/v2.2.2/lefthook_2.2.2_Linux_x86_64",
        "4fbf89eb7748c6aed84d833ee1a29edac48fae614468ca9a82896ec32f2800b6",
    ),
}


def install(folder, name, asset, digest):
    with urlopen("https://github.com/" + asset, timeout=90) as response:
        data = response.read()
    if hashlib.sha256(data).hexdigest() != digest:
        raise ValueError("Release checksum mismatch for " + name)
    if asset.endswith(".tar.gz"):
        with tarfile.open(fileobj=io.BytesIO(data), mode="r:gz") as archive:
            member, = [item for item in archive if item.isfile() and Path(item.name).name == name]
            data = archive.extractfile(member).read()
    target = folder / name
    target.write_bytes(data)
    target.chmod(0o755)


if __name__ == "__main__":
    directory = Path(os.environ["RUNNER_TEMP"]) / "checks"
    directory.mkdir()
    for binary, source in TOOLS.items():
        install(directory, binary, *source)
    with open(os.environ["GITHUB_PATH"], "a", encoding="utf-8") as stream:
        print(directory, file=stream)
