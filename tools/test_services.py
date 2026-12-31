"""Verify parallel container startup, partial-failure cleanup, and env restoration."""

import contextlib
import io
import os
from pathlib import Path
import socketserver
import subprocess
import sys
import tempfile
import threading
from types import SimpleNamespace
import unittest
from unittest.mock import patch

from cells_proof import programs as cells_programs
from cells_proof.servers import Servers
import services
from test_check import GRANDCHILD_SCRIPT, process_alive, wait_until

ENV_KEYS = ("TEST_DATABASE_URL", "DRIVER_POSTGRES", "DRIVER_REDIS", "DRIVER_AZURE")
PORT_MAP = {"5432": "15432", "6379": "16379", "10000": "20000"}


def _make_fake_docker(barrier, started, removed, fail_image=None):
    lock = threading.Lock()

    def fake_docker(*args, timeout=60, **environment):
        if args[0] == "run":
            name = args[args.index("--name") + 1]
            with lock:
                started.append(name)
            barrier.wait()
            if fail_image and fail_image in args:
                raise RuntimeError(f"Docker run failed for {fail_image}")
            return "cid"
        if args[0] == "ps":
            return ""
        if args[0] == "port":
            return f"127.0.0.1:{PORT_MAP[args[2]]}"
        if args[0] == "rm":
            assert "--force" in args and "--volumes" in args, f"Expected --force and --volumes in {args}"
            with lock:
                removed.append(args[-1])
            return ""
        raise AssertionError(f"Unexpected docker call: {args}")

    return fake_docker


class ContainerRuleTests(unittest.TestCase):
    def rule(self, platform, docker):
        with patch.object(services.sys, "platform", platform), patch.object(services, "docker", side_effect=docker) as called:
            return services.runs_linux_containers(), called.call_count

    def test_linux_always_counts_so_that_a_missing_docker_fails(self):
        self.assertEqual((True, 0), self.rule("linux", RuntimeError))

    def test_other_systems_ask_docker_for_linux_containers(self):
        self.assertEqual((True, 1), self.rule("darwin", ["linux"]))
        self.assertEqual((False, 1), self.rule("win32", ["windows"]))
        self.assertEqual((False, 1), self.rule("darwin", [""]))
        self.assertEqual((False, 1), self.rule("darwin", RuntimeError))


class ReasonTests(unittest.TestCase):
    """A failed run on another computer cannot be repeated, so its message must have the reason of Docker."""

    def test_a_failure_has_the_last_lines_of_docker_without_secrets(self):
        written = "".join(f"pull {number}\n" for number in range(20)) + "docker: port is taken, KEY=hidden-value\n\n"
        failed = subprocess.CompletedProcess([], 125, "", written)
        with patch.object(services.subprocess, "run", return_value=failed), self.assertRaises(RuntimeError) as raised:
            services.docker("run", "--publish", "127.0.0.1::5432", "postgres:19", KEY="hidden-value")
        self.assertEqual(
            "Docker run failed for 127.0.0.1::5432: pull 16 pull 17 pull 18 pull 19 docker: port is taken, KEY=***", str(raised.exception))


class RemovalTests(unittest.TestCase):
    """Run the whole context, with a Docker whose removals have these results."""

    def run_services(self, removals):
        removals = iter(removals)
        removed = []

        def run(command, **_):
            if command[1] != "rm":
                return subprocess.CompletedProcess(command, 0, "127.0.0.1:16379", "")
            removed.append(command[-1])
            result = next(removals)
            if result is None:
                raise subprocess.TimeoutExpired(command, 60)
            return subprocess.CompletedProcess(command, int(bool(result)), "", result)

        errors = io.StringIO()
        with patch.object(services.subprocess, "run", side_effect=run), \
             patch.object(services, "_probe_once", return_value=True), \
             patch.object(services.time, "sleep"), patch.dict(os.environ), contextlib.redirect_stderr(errors):
            with services.services([services._redis_spec()]):
                pass
        return removed, errors.getvalue()

    def test_slow_removal_is_tried_again_until_the_container_is_gone(self):
        removed, errors = self.run_services([None, "removal of container is already in progress", "No such container"])
        self.assertEqual(3, len(removed))
        self.assertEqual("", errors)

    def test_failed_removal_names_the_container_and_does_not_fail_the_run(self):
        removed, errors = self.run_services([None, None, None])
        self.assertEqual(3, len(removed))
        self.assertIn(f"docker rm --force --volumes {removed[0]}", errors)


@unittest.skipIf(os.name == "nt", "Windows has no owner label.")
class AbandonedTests(unittest.TestCase):
    """A run removes the containers of a killed run, and never a container whose owner can still live."""

    def setUp(self):
        self.owner = services.this_owner()
        self.machine, self.pid, self.start = self.owner.split("/")

    def ended(self):
        process = subprocess.Popen([sys.executable, "-c", "input()"], stdin=subprocess.PIPE)
        owner = f"{self.machine}/{process.pid}/{services._start_time(process.pid)}"
        self.assertFalse(services._is_gone(owner))
        process.kill()
        process.communicate()
        return owner

    def test_an_owner_is_gone_when_it_ended_or_when_another_process_has_its_id(self):
        self.assertTrue(services._is_gone(self.ended()))
        self.assertTrue(services._is_gone(f"{self.machine}/{self.pid}/1"))

    def test_an_owner_that_can_still_live_is_not_gone(self):
        for owner in (self.owner, f"other/{self.pid}/1", f"{self.machine}/0/1", f"{self.machine}/-1/1", f"{self.machine}/{self.pid}",
                      f"{self.machine}/{9 ** 30}/1", self.machine, ""):
            with self.subTest(owner):
                self.assertFalse(services._is_gone(owner))
        with patch.object(services, "_start_time", return_value=None):
            self.assertFalse(services._is_gone(f"{self.machine}/{self.pid}/1"))

    def test_only_the_containers_and_networks_of_an_ended_owner_are_removed(self):
        listed = f"ended {self.ended()}\nliving {self.owner}\nforeign other/{self.pid}/1\nempty "
        calls = []

        def docker(*args, **_):
            calls.append(args)
            return listed if args[:1] == ("ps",) or args[:2] == ("network", "ls") else ""

        with patch.object(services, "docker", side_effect=docker), contextlib.redirect_stderr(io.StringIO()) as errors:
            services.remove_abandoned()
        listings = [call for call in calls if "--filter" in call]
        self.assertTrue(all(f"label={services.OWNER_LABEL}" in call for call in listings))
        self.assertEqual([("rm", "--force", "--volumes", "ended"), ("network", "rm", "ended")], [call for call in calls if call not in listings])
        self.assertIn("ended", errors.getvalue())

    def test_failed_abandoned_network_removal_warns_and_continues(self):
        listed = f"net1 {self.ended()}\nnet2 {self.ended()}"
        removed = []

        def docker(*args, **_):
            if args[:1] == ("ps",):
                return ""
            if args[:2] == ("network", "ls"):
                return listed
            if args[:2] == ("network", "rm"):
                removed.append(args[2])
                if args[2] == "net1":
                    raise RuntimeError("Docker network failed for net1: has active endpoints")
                return ""
            raise AssertionError(f"Unexpected docker call: {args}")

        with patch.object(services, "docker", side_effect=docker), contextlib.redirect_stderr(io.StringIO()) as errors:
            services.remove_abandoned()
        self.assertEqual(["net1", "net2"], removed)
        self.assertIn("WARNING: network net1 can still exist", errors.getvalue())
        self.assertIn("docker network rm net1", errors.getvalue())

    def runs(self, *specs):
        """Return the arguments of each container that starts."""
        calls = []

        def docker(*args, **_):
            calls.append(args)
            return "127.0.0.1:16379" if args[0] == "port" else ""

        with patch.object(services, "docker", side_effect=docker), patch.object(services, "_probe_once", return_value=True), \
             patch.dict(os.environ), services.services(specs):
            return [call for call in calls if call[0] == "run"]

    def test_a_container_carries_the_label_of_its_owner(self):
        [run] = self.runs(services._redis_spec())
        self.assertEqual(f"{services.OWNER_LABEL}={self.owner}", run[run.index("--label") + 1])

    def test_the_tests_get_the_label_for_their_own_containers(self):
        with patch.dict(os.environ), services.services([]):
            self.assertEqual(f"{services.OWNER_LABEL}={self.owner}", os.environ[services.OWNER_VARIABLE])

    def test_only_postgres_keeps_its_files_in_memory(self):
        [run] = self.runs(services._postgres_spec(["TEST_DATABASE_URL"]))
        self.assertEqual("/var/lib/postgresql", run[run.index("--tmpfs") + 1])
        [run] = self.runs(services._redis_spec())
        self.assertNotIn("--tmpfs", run)


class Pong(socketserver.BaseRequestHandler):
    def handle(self):
        self.request.recv(64)
        self.request.sendall(b"+PONG\r\n")


@unittest.skipIf(os.name == "nt", "Windows has no SIGTERM that a process can handle.")
class StopTests(unittest.TestCase):
    def test_a_stop_signal_ends_every_process_and_removes_the_container(self):
        with tempfile.TemporaryDirectory() as directory, socketserver.TCPServer(("127.0.0.1", 0), Pong) as server:
            root = Path(directory)
            threading.Thread(target=server.serve_forever, daemon=True).start()
            self.addCleanup(server.shutdown)
            docker = root / "docker"
            docker.write_text(f"#!/bin/sh\necho \"$@\" >> '{root}/calls'\necho 127.0.0.1:{server.server_address[1]}\n")
            docker.chmod(0o755)
            configured = dict.fromkeys(ENV_KEYS, "configured") | {"DRIVER_REDIS": "", "PATH": f"{root}:{os.environ['PATH']}"}
            process = subprocess.Popen(
                [sys.executable, "-B", services.__file__, sys.executable, "-c", GRANDCHILD_SCRIPT, str(root / "pid")],
                env=os.environ | configured)
            self.addCleanup(process.kill)
            self.assertTrue(wait_until((root / "pid").exists))
            grandchild = int((root / "pid").read_text())
            process.terminate()
            self.assertEqual(128 + 15, process.wait(30))
            self.assertTrue(wait_until(lambda: not process_alive(grandchild)), "A process of the command survived.")
            calls = {line.split()[0]: line for line in (root / "calls").read_text().splitlines()}
            self.assertEqual({"ps", "network", "run", "port", "rm"}, calls.keys())
            self.assertEqual("rm --force --volumes " + calls["run"].split()[4], calls["rm"])


class ServicesTests(unittest.TestCase):
    def setUp(self):
        self._saved = {key: os.environ.get(key) for key in ENV_KEYS}
        for key in ENV_KEYS:
            os.environ.pop(key, None)

    def tearDown(self):
        for key, value in self._saved.items():
            if value is None:
                os.environ.pop(key, None)
            else:
                os.environ[key] = value

    def test_starts_all_services_in_parallel_and_restores_env_on_exit(self):
        started = []
        removed = []
        fake_docker = _make_fake_docker(threading.Barrier(3, timeout=5), started, removed)

        with patch.object(services, "docker", side_effect=fake_docker), \
             patch.object(services, "_probe_once", return_value=True):
            with services.services():
                self.assertEqual(3, len(started))
                self.assertIn("Port=15432;", os.environ["TEST_DATABASE_URL"])
                self.assertEqual(os.environ["TEST_DATABASE_URL"], os.environ["DRIVER_POSTGRES"])
                self.assertEqual("127.0.0.1:16379", os.environ["DRIVER_REDIS"])
                self.assertIn("http://127.0.0.1:20000/larasharp", os.environ["DRIVER_AZURE"])

        self.assertEqual(set(started), set(removed))
        for key in ENV_KEYS:
            self.assertNotIn(key, os.environ)

    def test_partial_startup_failure_cleans_up_every_container_and_preserves_env(self):
        started = []
        removed = []
        os.environ["TEST_DATABASE_URL"] = "existing-db"
        fake_docker = _make_fake_docker(
            threading.Barrier(3, timeout=5), started, removed, fail_image="redis:8-alpine",
        )

        with patch.object(services, "docker", side_effect=fake_docker), \
             patch.object(services, "_probe_once", return_value=False):
            with self.assertRaisesRegex(RuntimeError, "Docker run failed for redis:8-alpine"):
                with services.services():
                    self.fail("Context body should not run after partial startup failure")

        self.assertEqual(3, len(started))
        self.assertEqual(set(started), set(removed))
        self.assertEqual("existing-db", os.environ["TEST_DATABASE_URL"])
        self.assertNotIn("DRIVER_POSTGRES", os.environ)
        self.assertNotIn("DRIVER_REDIS", os.environ)
        self.assertNotIn("DRIVER_AZURE", os.environ)

    def test_skips_docker_when_all_connections_are_already_configured(self):
        for key in ENV_KEYS:
            os.environ[key] = f"configured-{key}"

        with patch.object(services, "docker") as docker_mock:
            with services.services():
                for key in ENV_KEYS:
                    self.assertEqual(f"configured-{key}", os.environ[key])

        docker_mock.assert_not_called()

    def test_restores_preexisting_empty_env_variable_value_after_exit(self):
        os.environ["DRIVER_REDIS"] = ""
        os.environ["TEST_DATABASE_URL"] = "db"
        os.environ["DRIVER_POSTGRES"] = "db"
        os.environ["DRIVER_AZURE"] = "azure"

        def fake_docker(*args, timeout=60, **environment):
            return "127.0.0.1:16379" if args[0] == "port" else ""

        with patch.object(services, "docker", side_effect=fake_docker), \
             patch.object(services, "_probe_once", return_value=True):
            with services.services():
                self.assertEqual("127.0.0.1:16379", os.environ["DRIVER_REDIS"])

        self.assertEqual("", os.environ["DRIVER_REDIS"])


class CellsProofServersCloseTests(unittest.TestCase):
    def _make_servers(self):
        hidden = SimpleNamespace(add=lambda _label, value: value)
        return Servers(Path("/tmp/dumps"), hidden)

    def test_close_skips_network_removal_when_network_create_failed(self):
        servers = self._make_servers()
        calls = []

        def fake_docker(*args, **_):
            calls.append(args)
            if args[:2] == ("network", "create"):
                raise RuntimeError("Docker network failed for create: daemon unavailable")
            return ""

        with patch.object(services, "remove_abandoned"), patch.object(services, "docker", side_effect=fake_docker):
            with self.assertRaisesRegex(RuntimeError, "daemon unavailable"):
                servers.start()
            servers.close()

        self.assertIsNone(servers._network)
        self.assertFalse(any(call[:2] == ("network", "rm") for call in calls))

    def test_close_warns_instead_of_raising_when_network_rm_fails(self):
        servers = self._make_servers()
        servers._network = "larasharp-test-net"

        def fake_docker(*args, **_):
            if args[:2] == ("network", "rm"):
                raise RuntimeError("Docker network failed for larasharp-test-net: has active endpoints")
            return ""

        errors = io.StringIO()
        with patch.object(services, "docker", side_effect=fake_docker), contextlib.redirect_stderr(errors):
            servers.close()

        self.assertIn("WARNING: network larasharp-test-net can still exist", errors.getvalue())
        self.assertIn("docker network rm larasharp-test-net", errors.getvalue())


class CellsProofProgramsTests(unittest.TestCase):
    def test_concurrent_start_assigns_distinct_logs_without_overwriting(self):
        workers = 8
        barrier = threading.Barrier(workers, timeout=5)
        fake_process = SimpleNamespace(poll=lambda: 0, returncode=0)

        def fake_start(command, *, stdout, **_):
            barrier.wait()
            stdout.write(f"worker-{command[0]}\n".encode())
            stdout.flush()
            return fake_process

        with tempfile.TemporaryDirectory() as directory:
            programs = cells_programs.Programs(Path(directory) / "logs", cells_programs.Secrets())
            started = [None] * workers
            errors = []

            def run_one(index):
                try:
                    started[index] = programs.start("build", [str(index)], None, None)
                except BaseException as error:  # pragma: no cover - surfaced by assertion below
                    errors.append(error)

            with patch.object(cells_programs, "start", side_effect=fake_start):
                threads = [threading.Thread(target=run_one, args=(index,)) for index in range(workers)]
                for thread in threads:
                    thread.start()
                for thread in threads:
                    thread.join(timeout=10)

            self.assertEqual([], errors)
            self.assertEqual(workers, len({program.log for program in started}))
            self.assertEqual({f"worker-{index}\n" for index in range(workers)}, {program.text() for program in started})
            self.assertEqual(workers, len(programs._started))


if __name__ == "__main__":
    unittest.main()
