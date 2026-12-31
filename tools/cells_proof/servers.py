"""The PostgreSQL servers and the Redis server of the proof."""

import os
import secrets
import socket
import subprocess
import sys
import time

import services
from cells_proof.programs import Failure, wait_until

IMAGE = "postgres:19"
START_LIMIT = 90
# The wrapper runs the tool of the image, because this computer may have none, or one of another version.
WRAPPER = """#!/usr/bin/env python3
import os
import subprocess
import sys

# Inside the network, a server has its name and the usual port. The question for the version names no server.
if "PGPORT" in os.environ:
    os.environ["PGHOST"], os.environ["PGPORT"] = {servers!r}[os.environ["PGPORT"]], "5432"
# Docker reads the values from the environment, so the command line has only the names.
names = [name for name in os.environ if name.startswith("PG") or name == "LC_ALL"]
sys.exit(subprocess.call([
    "docker", "exec", "--interactive", "--user", "{user}", *(part for name in names for part in ("--env", name)),
    "{container}", os.path.basename(sys.argv[0]), *sys.argv[1:]]))
"""


def free_port():
    with socket.socket() as listener:
        listener.bind((services.HOST, 0))
        return listener.getsockname()[1]


def _user():
    return f"{os.getuid()}:{os.getgid()}"


class Servers:
    """The containers of one run. They have a network of their own, so that they reach each other by name."""

    def __init__(self, dumps, hidden):
        self.dumps = dumps
        self.password = hidden.add("the password of the superuser", secrets.token_hex(24))
        self.names = {}
        self.ports = {}
        self._network = None

    def start(self):
        services.remove_abandoned()
        network = "larasharp-" + secrets.token_hex(12)
        services.docker("network", "create", "--label", f"{services.OWNER_LABEL}={services.this_owner()}", network)
        self._network = network
        for name in ("central", "east"):
            self._run(name, 5432, "--env", "POSTGRES_PASSWORD", "--mount", f"type=bind,source={self.dumps},target={self.dumps}", IMAGE,
                      "postgres", "-c", "max_connections=300")
        self._run("redis", 6379, "redis:8-alpine")
        for name in ("central", "east"):
            self.wait_ready(name)

    def _run(self, name, port, *arguments):
        self.names[name] = "larasharp-" + secrets.token_hex(12)
        self.ports[name] = free_port()
        # A restarted container gets a new number when Docker chose the port, so the port is chosen here.
        services.docker(
            "run", "--detach", "--init", "--name", self.names[name], "--network", self._network,
            "--label", f"{services.OWNER_LABEL}={services.this_owner()}",
            "--publish", f"{services.HOST}:{self.ports[name]}:{port}", *arguments,
            timeout=300, POSTGRES_PASSWORD=self.password)

    def wait_ready(self, name):
        def answers():
            try:
                return self.query(name, "postgres", "select 1") == "1"
            except RuntimeError:
                return False

        wait_until(f"the server {name} answers", answers, START_LIMIT)

    def query(self, name, database, sql):
        """Run SQL as the administrator of a server, and return the answer with one row in each line."""
        return services.docker(
            "exec", "--env", "PGPASSWORD", self.names[name], "psql", "--host=127.0.0.1", "--username=postgres",
            f"--dbname={database}", "--set=ON_ERROR_STOP=1", "--quiet", "--no-align", "--tuples-only", f"--command={sql}",
            PGPASSWORD=self.password)

    def restart(self, name, pause):
        """Stop a server, start it after a pause, and return for how many seconds it did not answer."""
        started = time.monotonic()
        services.docker("stop", self.names[name], timeout=120)
        time.sleep(pause)
        services.docker("start", self.names[name], timeout=120)
        self.wait_ready(name)
        return time.monotonic() - started

    def write_tools(self, folder):
        """Write programs with the names of the tools that a copy between two servers needs."""
        folder.mkdir()
        servers = {str(self.ports[name]): self.names[name] for name in ("central", "east")}
        for tool in ("pg_dump", "pg_restore"):
            path = folder / tool
            path.write_text(WRAPPER.format(servers=servers, user=_user(), container=self.names["east"]), encoding="utf-8")
            path.chmod(0o700)
        return folder

    def logs(self):
        return {name: self._log(container) for name, container in self.names.items()}

    @staticmethod
    def _log(container):
        # A container writes to both outputs, and only the shell joins them.
        found = subprocess.run(["docker", "logs", container], capture_output=True, text=True, timeout=60)
        if found.returncode:
            raise Failure(f"Docker cannot show the log of {container}")
        return found.stdout + found.stderr

    def close(self):
        for container in self.names.values():
            services.remove(container)
        if self._network:
            try:
                services.docker("network", "rm", self._network)
            except RuntimeError as error:
                print(f"WARNING: network {self._network} can still exist: {error}. "
                      f"Remove it with: docker network rm {self._network}", file=sys.stderr, flush=True)
