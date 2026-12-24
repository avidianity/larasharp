"""Verify parallel container startup, partial-failure cleanup, and env restoration."""

import os
import threading
import unittest
from unittest.mock import patch

import services

ENV_KEYS = ("TEST_DATABASE_URL", "DRIVER_POSTGRES", "DRIVER_REDIS", "DRIVER_AZURE")
PORT_MAP = {"5432": "15432", "6379": "16379", "10000": "20000"}


def _make_fake_docker(barrier, started, removed, fail_image=None):
    lock = threading.Lock()

    def fake_docker(*args, timeout=15, **environment):
        if args[0] == "run":
            name = args[args.index("--name") + 1]
            with lock:
                started.append(name)
            barrier.wait()
            if fail_image and fail_image in args:
                raise RuntimeError(f"Docker run failed for {fail_image}")
            return "cid"
        if args[0] == "port":
            return f"127.0.0.1:{PORT_MAP[args[2]]}"
        if args[0] == "rm":
            assert "--force" in args and "--volumes" in args, f"Expected --force and --volumes in {args}"
            with lock:
                removed.append(args[-1])
            return ""
        raise AssertionError(f"Unexpected docker call: {args}")

    return fake_docker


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

        with patch.object(services, "_docker", side_effect=fake_docker), \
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

        with patch.object(services, "_docker", side_effect=fake_docker), \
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

        with patch.object(services, "_docker") as docker_mock:
            with services.services():
                for key in ENV_KEYS:
                    self.assertEqual(f"configured-{key}", os.environ[key])

        docker_mock.assert_not_called()

    def test_restores_preexisting_empty_env_variable_value_after_exit(self):
        os.environ["DRIVER_REDIS"] = ""
        os.environ["TEST_DATABASE_URL"] = "db"
        os.environ["DRIVER_POSTGRES"] = "db"
        os.environ["DRIVER_AZURE"] = "azure"

        def fake_docker(*args, timeout=15, **environment):
            return "127.0.0.1:16379" if args[0] == "port" else ""

        with patch.object(services, "_docker", side_effect=fake_docker), \
             patch.object(services, "_probe_once", return_value=True):
            with services.services():
                self.assertEqual("127.0.0.1:16379", os.environ["DRIVER_REDIS"])

        self.assertEqual("", os.environ["DRIVER_REDIS"])


if __name__ == "__main__":
    unittest.main()
