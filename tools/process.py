"""Run commands for the package checks and stop with a clear message on failure."""

import subprocess
import sys


def run(command, cwd, env=None):
    subprocess.run(command, cwd=cwd, env=env, check=True)


def require(condition, message):
    if not condition:
        sys.exit(message)
