"""Run a command with isolated integration services."""

import base64
from concurrent.futures import ThreadPoolExecutor, as_completed
from contextlib import ExitStack, contextmanager
import os
import secrets
import signal
import socket
import subprocess
import sys
import threading
import time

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
        target = args[args.index("--publish") + 1] if args[0] == "run" else args[-1] if args[0] == "rm" else args[1]
        raise RuntimeError(f"Docker {args[0]} failed for {target}")
    return result.stdout.strip()


def _probe_once(port, probe, expected):
    try:
        with socket.create_connection((HOST, port), timeout=1) as connection:
            connection.sendall(probe)
            with connection.makefile("rb") as response:
                return response.read(len(expected)) == expected
    except OSError:
        return False


def _wait_ready(image, port, probe, expected, cancel):
    deadline = time.monotonic() + 60
    while time.monotonic() < deadline and not cancel.is_set():
        if _probe_once(port, probe, expected):
            return
        cancel.wait(0.2)
    if cancel.is_set():
        raise RuntimeError(f"{image} startup cancelled")
    raise RuntimeError(f"{image} did not become ready within 60 seconds")


def _start(stack, lock, cancel, spec):
    image, internal, probe, expected, command, environment, _ = spec
    name = "larasharp-" + secrets.token_hex(12)
    with lock:
        stack.callback(_docker, "rm", "--force", "--volumes", name)
    flags = [arg for key in environment for arg in ("--env", key)]
    _docker("run", "--rm", "--detach", "--name", name, "--publish",
            f"{HOST}::{internal}", *flags, image, *command, timeout=300, **environment)
    port = int(_docker("port", name, str(internal)).removeprefix(HOST + ":"))
    _wait_ready(image, port, probe, expected, cancel)
    return port


def _provide(stack, key, value):
    if key in os.environ:
        stack.callback(os.environ.__setitem__, key, os.environ[key])
    else:
        stack.callback(os.environ.pop, key, None)
    os.environ[key] = value


def _postgres_spec(missing):
    password = secrets.token_hex(24)
    # A protocol 3 startup message must elicit AuthenticationRequest (R).
    startup = b"\x00\x03\x00\x00user\x00postgres\x00\x00"
    probe = (len(startup) + 4).to_bytes(4, "big") + startup
    return (
        "postgres:19", 5432, probe, b"R",
        # The databases are disposable, so waiting for disk flushes only makes tests slow and flaky.
        # A test reads the log through SQL, to prove that it has no password.
        ("postgres", "-c", "fsync=off", "-c", "full_page_writes=off", "-c", "synchronous_commit=off", "-c", "logging_collector=on"),
        {"POSTGRES_PASSWORD": password},
        lambda port: [(key, f"Host={HOST};Port={port};Database=postgres;"
                            f"Username=postgres;Password={password}") for key in missing],
    )


def _redis_spec():
    return (
        "redis:8-alpine", 6379, b"PING\r\n", b"+PONG\r\n", (), {},
        lambda port: [("DRIVER_REDIS", f"{HOST}:{port}")],
    )


def _azure_spec():
    key = base64.b64encode(secrets.token_bytes(64)).decode("ascii")
    return (
        "mcr.microsoft.com/azure-storage/azurite:latest", 10000,
        b"GET /larasharp?comp=list HTTP/1.1\r\nHost: 127.0.0.1\r\n\r\n",
        b"HTTP/1.1 403",
        ("azurite-blob", "--blobHost", "0.0.0.0", "--silent", "--skipApiVersionCheck"),
        {"AZURITE_ACCOUNTS": f"larasharp:{key}"},
        lambda port: [("DRIVER_AZURE", f"DefaultEndpointsProtocol=http;AccountName=larasharp;"
                                       f"AccountKey={key};BlobEndpoint=http://{HOST}:{port}/larasharp")],
    )


def _planned_services():
    specs = []
    missing = [key for key in POSTGRES if not os.environ.get(key)]
    if missing:
        specs.append(_postgres_spec(missing))
    if not os.environ.get("DRIVER_REDIS"):
        specs.append(_redis_spec())
    if not os.environ.get("DRIVER_AZURE"):
        specs.append(_azure_spec())
    return specs


@contextmanager
def services(specs=None):
    """Supply missing test connections for the duration of the context."""
    with ExitStack() as stack:
        specs = _planned_services() if specs is None else specs
        if specs:
            lock = threading.Lock()
            cancel = threading.Event()
            with ThreadPoolExecutor(max_workers=len(specs)) as pool:
                future_map = {pool.submit(_start, stack, lock, cancel, spec): spec[-1] for spec in specs}
                results = []
                try:
                    for future in as_completed(future_map):
                        results.append((future_map[future], future.result()))
                except Exception:
                    cancel.set()
                    raise
            for bind, port in results:
                for key, value in bind(port):
                    _provide(stack, key, value)
        yield


def application_postgres(key):
    """Supply an empty PostgreSQL server for one application, and its connection string in the variable."""
    return services([_postgres_spec([key])])


def postgres_settings(key):
    """Return the settings of an application for the PostgreSQL server in the variable."""
    values = dict(pair.split("=", 1) for pair in os.environ[key].split(";"))
    names = {"HOST": "Host", "PORT": "Port", "DATABASE": "Database", "USERNAME": "Username", "PASSWORD": "Password"}
    return {"DB_CONNECTION": "pgsql", **{f"DB_{name}": values[key] for name, key in names.items()}}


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
