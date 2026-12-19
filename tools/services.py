"""Run a command with isolated integration services."""

import base64
import os
import secrets
import signal
import socket
import subprocess
import sys
import time
from contextlib import ExitStack, contextmanager

HOST = "127.0.0.1"
POSTGRES = ("TEST_DATABASE_URL", "DRIVER_POSTGRES")


def _docker(*args, timeout=15, **environment):
    try:
        result = subprocess.run(
            ["docker", *args], env={**os.environ, **environment},
            capture_output=True, text=True, timeout=timeout,
        )
    except (OSError, subprocess.TimeoutExpired):
        raise RuntimeError(f"Docker {args[0]} unavailable or timed out") from None
    if result.returncode and not (args[0] == "rm" and "No such container" in result.stderr):
        target = args[args.index("--publish") + 1] if args[0] == "run" else args[1]
        raise RuntimeError(f"Docker {args[0]} failed for {target}")
    return result.stdout.strip()


def _start(stack, image, internal, probe, expected, *command, **environment):
    name = "larasharp-" + secrets.token_hex(12)
    stack.callback(_docker, "rm", name, "--force")
    flags = [arg for key in environment for arg in ("--env", key)]
    _docker("run", "--rm", "--detach", "--name", name, "--publish",
            f"{HOST}::{internal}", *flags, image, *command, timeout=300, **environment)
    port = int(_docker("port", name, str(internal)).removeprefix(HOST + ":"))
    deadline = time.monotonic() + 60
    while time.monotonic() < deadline:
        try:
            with socket.create_connection((HOST, port), timeout=1) as connection:
                connection.sendall(probe)
                with connection.makefile("rb") as response:
                    if response.read(len(expected)) == expected:
                        return port
        except OSError:
            pass
        time.sleep(0.2)
    raise RuntimeError(f"{image} did not become ready within 60 seconds")


@contextmanager
def services():
    """Supply missing test connections for the duration of the context."""
    with ExitStack() as stack:
        def provide(key, value):
            if key in os.environ:
                stack.callback(os.environ.__setitem__, key, os.environ[key])
            else:
                stack.callback(os.environ.pop, key, None)
            os.environ[key] = value

        missing = [key for key in POSTGRES if not os.environ.get(key)]
        if missing:
            password = secrets.token_hex(24)
            # A protocol 3 startup message must elicit AuthenticationRequest (R).
            startup = b"\x00\x03\x00\x00user\x00postgres\x00\x00"
            probe = (len(startup) + 4).to_bytes(4, "big") + startup
            port = _start(stack, "postgres:19", 5432, probe, b"R",
                          POSTGRES_PASSWORD=password)
            for key in missing:
                provide(key, f"Host={HOST};Port={port};Database=postgres;"
                             f"Username=postgres;Password={password}")

        if not os.environ.get("DRIVER_REDIS"):
            port = _start(stack, "redis:8-alpine", 6379, b"PING\r\n", b"+PONG\r\n")
            provide("DRIVER_REDIS", f"{HOST}:{port}")

        if not os.environ.get("DRIVER_AZURE"):
            key = base64.b64encode(secrets.token_bytes(64)).decode("ascii")
            port = _start(
                stack, "mcr.microsoft.com/azure-storage/azurite:latest", 10000,
                b"GET /larasharp?comp=list HTTP/1.1\r\nHost: 127.0.0.1\r\n\r\n",
                b"HTTP/1.1 403", "azurite-blob", "--blobHost", "0.0.0.0",
                "--silent", "--skipApiVersionCheck", AZURITE_ACCOUNTS=f"larasharp:{key}",
            )
            provide("DRIVER_AZURE", f"DefaultEndpointsProtocol=http;AccountName=larasharp;"
                                    f"AccountKey={key};BlobEndpoint=http://{HOST}:{port}/larasharp")
        yield


def _terminate(signum, frame):
    raise SystemExit(128 + signum)


if __name__ == "__main__":
    if len(sys.argv) < 2:
        sys.exit("Usage: python3 -B tools/services.py <program> [args ...]")
    signal.signal(signal.SIGTERM, _terminate)
    try:
        with services():
            status = subprocess.run(sys.argv[1:]).returncode
        sys.exit(status if status >= 0 else 128 - status)
    except RuntimeError as error:
        sys.exit(str(error))
    except KeyboardInterrupt:
        sys.exit(130)
