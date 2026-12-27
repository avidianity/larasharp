"""Exercise the cache migration across immediate shutdown of a private PostgreSQL server."""

from pathlib import Path
import subprocess
import time
import uuid


def docker(*args, sql=None):
    return subprocess.run(
        ["docker", *args], input=sql, text=True, capture_output=True, check=True, timeout=60,
    ).stdout.strip()


def verify():
    name = "larasharp-cache-recovery-" + uuid.uuid4().hex
    migration = Path(__file__).resolve().parents[1] / "database/migrations/pgsql/20261227000000_cache.sql"
    container = docker("run", "--detach", "--name", name, "--network", "none",
                       "--env", "POSTGRES_HOST_AUTH_METHOD=trust", "postgres:19")

    def ready():
        for _ in range(120):
            if docker("exec", container, "sh", "-c",
                      'test "$(cat /proc/1/comm)" = postgres && pg_isready -U postgres -q && echo ready || true') == "ready":
                return
            time.sleep(0.25)
        raise TimeoutError("PostgreSQL did not start")

    def run(sql):
        return docker("exec", "-i", container, "psql", "-XAtq", "-v", "ON_ERROR_STOP=1", "-U", "postgres", sql=sql)

    try:
        ready()
        run(migration.read_text().split("-- +migrate Down")[0])
        run("""
            insert into framework.cache_entries values ('data:test', 'key', 'value', 9223372036854775807);
            insert into framework.cache_locks values ('locks:test', 'key', 'owner', 9223372036854775807);
            checkpoint;
        """)
        docker("exec", "--user", "postgres", container, "pg_ctl", "stop", "-m", "immediate", "-W")
        docker("wait", container)
        docker("start", container)
        ready()
        result = run("""
            select count(*) from framework.cache_entries;
            select value from framework.cache_locks where scope = 'locks:test' and key = 'key'
                and expires > extract(epoch from clock_timestamp()) * 1000;
        """)
        if result.splitlines() != ["0", "owner"]:
            raise AssertionError(result)
        print("Recovery retained the lock and removed the cached value.")
    finally:
        docker("rm", "--force", "--volumes", container)


if __name__ == "__main__":
    verify()
