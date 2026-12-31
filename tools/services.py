"""Run a command with isolated integration services."""

import base64
from concurrent.futures import ThreadPoolExecutor, as_completed
from contextlib import ExitStack, contextmanager
import os
import platform
import re
import secrets
import socket
import subprocess
import sys
import threading
import time

from process import exit_on_stop_signals, run_stoppable

HOST = "127.0.0.1"
POSTGRES = ("TEST_DATABASE_URL", "DRIVER_POSTGRES")
REMOVE_ATTEMPTS = 3
REASON_LINES = 5
OWNER_LABEL = "larasharp.tests.owner"
# The tests put this label on the containers that they start themselves, so that the next run removes those of a killed run.
OWNER_VARIABLE = "LARASHARP_TEST_LABEL"


def docker(*args, timeout=60, **environment):
    try:
        result = subprocess.run(
            ["docker", *args], env={**os.environ, **environment},
            capture_output=True, text=True, timeout=timeout,
        )
    except (OSError, subprocess.TimeoutExpired):
        raise RuntimeError(f"Docker {args[0]} unavailable or timed out") from None
    if result.returncode and not (args[0] == "rm" and "No such container" in result.stderr):
        target = args[args.index("--publish") + 1] if args[0] == "run" else args[-1] if args[0] == "rm" else args[1]
        raise RuntimeError(f"Docker {args[0]} failed for {target}{_reason(result.stderr, environment.values())}")
    return result.stdout.strip()


def _reason(stderr, hidden):
    """Return the last lines that Docker wrote, without the passwords and keys of the services."""
    lines = [line.strip() for line in stderr.splitlines() if line.strip()]
    text = " ".join(lines[-REASON_LINES:])
    for value in hidden:
        text = text.replace(value, "***")
    return f": {text}" if text else ""


def remove(name):
    """Remove a container. A failure is reported and never raised, because it says nothing about the command that ran."""
    for attempt in range(REMOVE_ATTEMPTS):
        if attempt:
            # Docker refuses a second removal while the first one, which timed out here, still runs.
            time.sleep(2)
        try:
            return docker("rm", "--force", "--volumes", name)
        except RuntimeError as error:
            problem = error
    print(f"WARNING: container {name} can still exist: {problem}. "
          f"Remove it with: docker rm --force --volumes {name}", file=sys.stderr, flush=True)


def _machine():
    """Return what tells apart the systems whose process IDs one Docker server can see, or None when nothing does.

    Containers and sandboxes on one computer have their own process IDs, and a Docker server can serve several computers.
    """
    if os.name == "nt":
        return None
    if sys.platform != "linux":
        return platform.node() or None
    try:
        with open("/proc/sys/kernel/random/boot_id", encoding="ascii") as boot:
            return f"{boot.read().strip()}-{os.stat('/proc/self/ns/pid').st_ino}"
    except OSError:
        return None


def _start_time(pid):
    """Return when a process started, or None when that is unknown."""
    try:
        if sys.platform == "linux":
            with open(f"/proc/{pid}/stat", encoding="utf-8", errors="replace") as stat:
                # The second field is the name of the program, which can hold spaces and parentheses.
                return stat.read().rpartition(")")[2].split()[19]
        shown = subprocess.run(["ps", "-o", "lstart=", "-p", str(pid)], env={**os.environ, "LC_ALL": "C", "TZ": "UTC"},
                               capture_output=True, text=True, timeout=10)
        return "-".join(shown.stdout.split()) or None
    except (OSError, IndexError, subprocess.TimeoutExpired):
        return None


def this_owner():
    """Return the label value that names this process, or None when this system cannot tell processes apart."""
    machine = _machine()
    start = machine and _start_time(os.getpid())
    return f"{machine}/{os.getpid()}/{start}" if start else None


def _is_gone(owner):
    """Return whether the process of a label value has certainly ended. Its ID can belong to a new process by now."""
    match = re.fullmatch(r"([^/]+)/([1-9]\d*)/([^/]+)", owner)
    if not match or match[1] != _machine():
        return False
    try:
        os.kill(int(match[2]), 0)
    except ProcessLookupError:
        return True
    except (OSError, OverflowError):
        pass
    return _start_time(match[2]) not in (None, match[3])


def remove_abandoned():
    """Remove the containers and networks of earlier runs that were killed before they could remove them."""
    for name in _abandoned("ps", "--all", "{{.Names}}"):
        print(f"Removing container {name}, whose run was killed.", file=sys.stderr, flush=True)
        remove(name)
    for name in _abandoned("network", "ls", "{{.Name}}"):
        print(f"Removing network {name}, whose run was killed.", file=sys.stderr, flush=True)
        try:
            docker("network", "rm", name)
        except RuntimeError as error:
            print(f"WARNING: network {name} can still exist: {error}. "
                  f"Remove it with: docker network rm {name}", file=sys.stderr, flush=True)


def _abandoned(*command):
    """Return the names that a Docker list command shows and whose run has ended. The last argument is the template of the name."""
    *listing, name = command
    try:
        listed = docker(*listing, "--filter", f"label={OWNER_LABEL}", "--format", f'{name} {{{{.Label "{OWNER_LABEL}"}}}}')
    except RuntimeError:
        return []  # The start of the services reports a Docker that does not work.
    return [name for name, _, owner in (line.partition(" ") for line in listed.splitlines()) if _is_gone(owner)]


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
    image, internal, probe, expected, command, environment, memory, _ = spec
    name = "larasharp-" + secrets.token_hex(12)
    with lock:
        stack.callback(remove, name)
    owner = this_owner()
    flags = ["--label", f"{OWNER_LABEL}={owner}"] if owner else []
    flags += [arg for key in environment for arg in ("--env", key)]
    flags += [arg for folder in memory for arg in ("--tmpfs", folder)]
    docker("run", "--rm", "--detach", "--name", name, "--publish",
            f"{HOST}::{internal}", *flags, image, *command, timeout=300, **environment)
    port = int(docker("port", name, str(internal)).removeprefix(HOST + ":"))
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
        ("postgres", "-c", "fsync=off", "-c", "full_page_writes=off", "-c", "synchronous_commit=off",
         # A test reads the log through SQL, to prove that it has no password.
         "-c", "logging_collector=on",
         # The integration tests run in parallel and come close to the default of 100.
         "-c", "max_connections=300"),
        {"POSTGRES_PASSWORD": password},
        # The tests create more than a thousand databases, and a disk writes all their files.
        ("/var/lib/postgresql",),
        lambda port: [(key, f"Host={HOST};Port={port};Database=postgres;"
                            f"Username=postgres;Password={password}") for key in missing],
    )


def _redis_spec():
    return (
        "redis:8-alpine", 6379, b"PING\r\n", b"+PONG\r\n", (), {}, (),
        lambda port: [("DRIVER_REDIS", f"{HOST}:{port}")],
    )


def _azure_spec():
    key = base64.b64encode(secrets.token_bytes(64)).decode("ascii")
    return (
        "mcr.microsoft.com/azure-storage/azurite:latest", 10000,
        b"GET /larasharp?comp=list HTTP/1.1\r\nHost: 127.0.0.1\r\n\r\n",
        b"HTTP/1.1 403",
        ("azurite-blob", "--blobHost", "0.0.0.0", "--silent", "--skipApiVersionCheck"),
        {"AZURITE_ACCOUNTS": f"larasharp:{key}"}, (),
        lambda port: [("DRIVER_AZURE", f"DefaultEndpointsProtocol=http;AccountName=larasharp;"
                                       f"AccountKey={key};BlobEndpoint=http://{HOST}:{port}/larasharp")],
    )


def planned_services(names=("postgres", "redis", "azure")):
    """Return the named services whose connection the environment does not supply."""
    specs = []
    missing = [key for key in POSTGRES if not os.environ.get(key)]
    if "postgres" in names and missing:
        specs.append(_postgres_spec(missing))
    if "redis" in names and not os.environ.get("DRIVER_REDIS"):
        specs.append(_redis_spec())
    if "azure" in names and not os.environ.get("DRIVER_AZURE"):
        specs.append(_azure_spec())
    return specs


@contextmanager
def services(specs=None):
    """Supply missing test connections for the duration of the context."""
    with ExitStack() as stack:
        specs = planned_services() if specs is None else specs
        if specs:
            lock = threading.Lock()
            cancel = threading.Event()
            with ThreadPoolExecutor(max_workers=len(specs) + 1) as pool:
                pool.submit(remove_abandoned)
                future_map = {pool.submit(_start, stack, lock, cancel, spec): spec[-1] for spec in specs}
                results = []
                try:
                    for future in as_completed(future_map):
                        results.append((future_map[future], future.result()))
                except BaseException:
                    cancel.set()
                    raise
            for bind, port in results:
                for key, value in bind(port):
                    _provide(stack, key, value)
        owner = this_owner()
        if owner:
            _provide(stack, OWNER_VARIABLE, f"{OWNER_LABEL}={owner}")
        yield


def runs_linux_containers():
    """Return whether this system can start the services, such as Linux, or macOS and Windows with a Docker desktop.

    Linux always counts, so that a missing Docker fails the checks there instead of making them smaller.
    """
    if sys.platform == "linux":
        return True
    try:
        return docker("info", "--format", "{{.OSType}}") == "linux"
    except RuntimeError:
        return False


def application_postgres(key):
    """Supply an empty PostgreSQL server for one application, and its connection string in the variable."""
    return services([_postgres_spec([key])])


def postgres_settings(key):
    """Return the settings of an application for the PostgreSQL server in the variable."""
    values = dict(pair.split("=", 1) for pair in os.environ[key].split(";"))
    names = {"HOST": "Host", "PORT": "Port", "DATABASE": "Database", "USERNAME": "Username", "PASSWORD": "Password"}
    return {"DB_CONNECTION": "pgsql", **{f"DB_{name}": values[key] for name, key in names.items()}}


if __name__ == "__main__":
    if len(sys.argv) < 2:
        sys.exit("Usage: python3 -B tools/services.py <program> [args ...]")
    exit_on_stop_signals()
    try:
        with services():
            run_stoppable(sys.argv[1:], cleanup_limit=15)
    except subprocess.CalledProcessError as error:
        sys.exit(error.returncode if error.returncode >= 0 else 128 - error.returncode)
    except RuntimeError as error:
        sys.exit(str(error))
    except KeyboardInterrupt:
        sys.exit(130)
