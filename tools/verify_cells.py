"""Run two cells, two routers and the control tool from the packed packages, and prove that visitors lose nothing."""

import argparse
import json
from pathlib import Path
import shutil
import signal
import sys
import tempfile
import time

from cells_proof.applications import Applications
from cells_proof.client import ask_directly
from cells_proof.deployment import Deployment
from cells_proof.programs import Failure, Programs, Secrets, wait_until
from cells_proof.servers import Servers
from cells_proof.story import Records, Story
from cells_proof.traffic import Traffic
from cells_proof.verdict import Verdict
from process import exit_on_stop_signals
from services import HOST, runs_linux_containers
from verify_packages import Installer, default_version, pack_all

TENANTS = ("acme", "beta")
# A router reads the routes once a second.
ROUTES_LIMIT = 5


def parse_args(argv=None):
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--version", default=default_version(), help="Package version to pack and test")
    parser.add_argument("--feed", type=Path, help="Use the packages in this directory instead of packing them")
    parser.add_argument("--keep", type=Path, help="Copy the logs, the answers and the journal into this directory")
    return parser.parse_args(argv)


def build(options, scratch, programs):
    feed = options.feed.resolve() if options.feed else scratch / "feed"
    if not options.feed:
        feed.mkdir()
        pack_all(feed, options.version)
    applications = Applications(programs, Installer(feed, options.version, scratch), scratch / "source")
    applications.build()
    return applications


def set_up(applications, servers, scratch, programs):
    deployment = Deployment(programs, applications, servers, scratch)
    deployment.prepare_central()
    deployment.create_cell("cell-a", "1.0.0")
    deployment.create_cell("cell-b", "1.1.0")
    deployment.allow_moves()
    deployment.create_router_login()
    for name in ("router-1", "router-2"):
        deployment.start_router(name)
    for tenant in TENANTS:
        deployment.create_tenant(tenant, deployment.cells["cell-a"])
        for _, port in deployment.routers.values():
            wait_until(f"a router knows {tenant}", lambda: ask_directly(f"http://{HOST}:{port}", tenant, "GET", "/session")[0] == 401, ROUTES_LIMIT)
    return deployment


def prove(options, scratch, programs, servers):
    started = time.monotonic()
    applications = build(options, scratch, programs)
    print(f"Built the programs from the packages: {time.monotonic() - started:.1f} s", flush=True)
    started = time.monotonic()
    servers.start()
    deployment = set_up(applications, servers, scratch, programs)
    print(f"Created the servers, two cells and two tenants: {time.monotonic() - started:.1f} s", flush=True)
    records = Records(daily_at=deployment.plan_daily_task(), tasks_from=time.time())
    traffic = Traffic(TENANTS, deployment.routers, deployment.open_jobs)
    story = Story(deployment, traffic, records)
    for tenant in TENANTS:
        traffic.keep(tenant, "the start")
    traffic.start()
    try:
        story.tell()
        traffic.stop()
    finally:
        traffic.end()
        if options.keep:
            keep(options.keep, scratch, traffic, records)
    orders = {tenant: story.orders(tenant) for tenant in TENANTS}
    story.finish()
    if options.keep:
        keep(options.keep, scratch, traffic, records, orders)
    leaks = programs.leaks() | {f"container {name}": found for name, text in servers.logs().items() if (found := programs.secrets.names_in(text))}
    return Verdict(traffic, records, deployment.journal_lines(), orders, leaks)


def keep(target, scratch, traffic, records, orders=None):
    for name in ("logs", "journal"):
        shutil.copytree(scratch / name, target / name, dirs_exist_ok=True)
    text = json.dumps({"answers": [vars(answer) for answer in traffic.client.answers], "steps": [vars(step) for step in records.steps], "orders": orders,
                       "strays": records.strays, "killed_job": records.killed_job, "discarded_database": records.discarded_database,
                       "daily_at": records.daily_at, "tasks_from": records.tasks_from, "tasks_until": records.tasks_until,
                       "keepsakes": [vars(keepsake) for keepsake in traffic.keepsakes],
                       "listeners": {name: {"events": listener.events, "closings": listener.closings} for name, listener in traffic.listeners.items()}})
    (target / "answers.json").write_text(text, encoding="utf-8")


def stop_on_interrupt(*_):
    # A second Ctrl+C must not interrupt the cleanup.
    signal.signal(signal.SIGINT, signal.SIG_IGN)
    sys.exit("Stopped with Ctrl+C before the proof was complete.")


def main():
    options = parse_args()
    exit_on_stop_signals()
    signal.signal(signal.SIGINT, stop_on_interrupt)
    if not runs_linux_containers():
        sys.exit("The proof of the cells needs Docker with Linux containers.")
    with tempfile.TemporaryDirectory(prefix="larasharp-cells-", ignore_cleanup_errors=True) as directory:
        scratch = Path(directory).resolve()
        (scratch / "dumps").mkdir()
        programs = Programs(scratch / "logs", Secrets())
        servers = Servers(scratch / "dumps", programs.secrets)
        try:
            verdict = prove(options, scratch, programs, servers)
        except Failure as failure:
            if options.keep:
                shutil.copytree(scratch / "logs", options.keep / "logs", dirs_exist_ok=True)
            details = [f"The last lines of {failure.program.name}:", programs.last_lines(failure.program)] if failure.program else []
            sys.exit("\n".join([f"FAILED: {programs.secrets.hide(str(failure))}", *details]))
        finally:
            programs.close()
            servers.close()
    print(*verdict.summary(), sep="\n")
    if verdict.problems:
        sys.exit("\n".join(["The proof failed:", *(f"- {problem}" for problem in verdict.problems)]))


if __name__ == "__main__":
    main()
