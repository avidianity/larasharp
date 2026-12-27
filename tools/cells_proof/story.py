"""The life of a deployment, from the first cell to the retirement of one, while visitors use it all the time."""

from contextlib import contextmanager
from dataclasses import dataclass, field
import time

from cells_proof.client import ask_directly
from cells_proof.jobs import due_minutes
from cells_proof.programs import Failure, wait_until
from cells_proof.servers import free_port

STEADY = 3
RECOVERY = 60
HELD_JOB = 4000
OUTAGE = 4
# The control tool needs this time from its start until it closes the tenant.
LEAD = 3
# A task that was due during a move runs in the next minute after it.
DAILY_LIMIT = 90
# `tenant:drop-copy` keeps the way back for 7 days, and nobody waits that long here.
AGE = "update framework.tenant_moves set switched_at = switched_at - interval '8 days', closed_at = closed_at - interval '8 days', " \
      "finished_at = finished_at - interval '8 days'"


@dataclass
class Step:
    name: str
    started: float
    ended: float = 0.0
    # The tenants that may get a refusal, and the reason why any tenant may lose an answer.
    closes: tuple = ()
    disturbs: str | None = None


@dataclass
class Records:
    """What the story knows and the verdict needs."""

    steps: list = field(default_factory=list)
    strays: list = field(default_factory=list)
    killed_job: int = 0
    discarded_database: str = ""
    seconds_without_central: float = 0.0
    # When the daily task is due, and the time in which the task of each minute must run.
    daily_at: float = 0.0
    tasks_from: float = 0.0
    tasks_until: float = 0.0


class Story:
    def __init__(self, deployment, traffic, records):
        self._deployment = deployment
        self._traffic = traffic
        self._records = records
        self._old, self._new = deployment.cells["cell-a"], deployment.cells["cell-b"]

    @contextmanager
    def _step(self, name, **options):
        for tenant in ("acme", "beta"):
            self._traffic.keep(tenant, f"before {len(self._records.steps)}")
        step = Step(name, time.time(), **options)
        self._records.steps.append(step)
        print(f"  {name} ...", flush=True)
        yield step
        for tenant in ("acme", "beta"):
            self._wait_served(tenant)
        step.ended = time.time()
        print(f"  {name}: {step.ended - step.started:.1f} s", flush=True)
        self._deployment.check_running()
        self._traffic.check()
        for tenant in step.closes:
            self._wait_heard(tenant, step.ended)
        time.sleep(STEADY)

    def _wait_served(self, tenant):
        since = time.time()
        wait_until(f"{tenant} is served again", lambda: any(
            answer.tenant == tenant and answer.kind == "write" and answer.status == 200 and answer.started > since
            for answer in self._traffic.client.answers[-200:]), RECOVERY)

    def _wait_heard(self, tenant, since):
        """Wait until the browser of a tenant hears of an order that was made after a step."""
        def is_heard():
            made = {answer.number for answer in self._traffic.client.answers[-2000:]
                    if answer.tenant == tenant and answer.kind == "write" and answer.status == 200 and answer.started > since}
            return any(event["Number"] in made for _, event in self._traffic.listeners[tenant].events[-2000:])

        wait_until(f"{tenant} hears a broadcast again", is_heard, RECOVERY)

    def _wait_for_daily_time(self):
        """Wait until the daily task is almost due, so that it becomes due during the next move."""
        pause = self._records.daily_at - LEAD - time.time()
        if pause > 0:
            print(f"  waiting {pause:.0f} s for the time of the daily task ...", flush=True)
            time.sleep(pause)

    def _wait_for_daily_task(self):
        """Wait until the daily task ran for each tenant, because a task that is due during an outage does not run later."""
        limit = max(0, round(self._records.daily_at - time.time())) + DAILY_LIMIT
        wait_until("the daily task ran for each tenant", lambda: {"acme", "beta"} <= {
            line[2] for line in self._deployment.journal_lines() if line[1] == "daily"}, limit)

    def tell(self):
        with self._step("deploy 1.0.1 to cell-a"):
            self._deploy("1.0.1")
        self._send_to_wrong_cell(self._new)
        with self._step("move acme to cell-b", closes=("acme",)):
            self._deployment.move("acme", self._new)
        self._records.discarded_database = self._database_of("acme")
        self._send_to_wrong_cell(self._old)
        with self._step("bring acme back", closes=("acme",)):
            self._deployment.control("tenant:move", "acme", "--back", "--discard-changes", limit=180)
        self._send_to_wrong_cell(self._new)
        self._wait_for_daily_time()
        with self._step("move acme to cell-b again", closes=("acme",)):
            self._deployment.move("acme", self._new)
        self._wait_for_daily_task()
        with self._step("restart the central database", closes=("acme", "beta"), disturbs="the central database"):
            self._records.seconds_without_central = self._deployment.servers.restart("central", OUTAGE)
        with self._step("move beta to cell-b", closes=("beta",)):
            self._deployment.move("beta", self._new)
        # A move keeps the tenant closed for up to 5 minutes when a process died before it, so nothing dies until the moves are over.
        with self._step("kill a worker during a job"):
            self._kill_worker()
        with self._step("kill a router", disturbs="router-2"):
            self._kill_router("router-2")
        with self._step("delete the old copies and retire cell-a"):
            self._retire()

    def _deploy(self, version):
        """The steps of the guide, in its order."""
        deployment, cell = self._deployment, self._old
        description = deployment.describe(version)
        deployment.control("cell:check", cell.name, f"--description={description}")
        deployment.application(version, "cell:migrate", cell=cell, owner=True)
        deployment.application(version, "tenant:migrate", cell=cell)
        old_web, url = cell.running["serve"], f"http://127.0.0.1:{free_port()}"
        cell.running["serve"] = deployment.start_process(cell, "serve", version, url)
        for role in ("queue", "schedule"):
            deployment.replace_process(cell, role, version)
        switched = deployment.control("cell:switch", cell.name, f"--version={version}", f"--url={url}", f"--description={description}")
        if "may stop now" not in switched:
            raise Failure("cell:switch did not say that the old processes may stop")
        old_web.stop()
        cell.version, cell.url = version, url

    def _kill_router(self, name):
        self._deployment.routers[name][0].kill()
        time.sleep(STEADY)
        self._deployment.start_router(name)

    def _kill_worker(self):
        """Kill the worker of cell-b while it runs a job, and start another one."""
        held = self._traffic.order("acme", hold=HELD_JOB)
        if held.status != 200:
            raise Failure(f"The long order got {held.status}")
        worker = self._new.running["queue"]
        wait_until("the long job runs", lambda: self._journal_has("job-start", held.number), RECOVERY, worker)
        worker.kill()
        self._records.killed_job = held.number
        self._new.running["queue"] = self._deployment.start_process(self._new, "queue", self._new.version)
        wait_until("another worker runs the long job again", lambda: self._journal_has("job-end", held.number), 90, self._new.running["queue"])

    def _journal_has(self, event, number):
        return any(line[1] == event and line[3] == str(number) for line in self._deployment.journal_lines())

    def _retire(self):
        deployment, cell = self._deployment, self._old
        deployment.central(AGE)
        for tenant in ("acme", "beta"):
            deployment.control("tenant:drop-copy", tenant)
        deployment.control("cell:drain", cell.name)
        wait_until("the workers of cell-a have no job left", lambda: self._jobs(cell) == 0, RECOVERY, cell.running["queue"])
        for role in list(cell.running):
            cell.running.pop(role).stop()
        deployment.control("cell:retire", cell.name)

    def _jobs(self, cell):
        return int(self._deployment.central(f"select count(*) from framework.jobs where queue like '%{cell.name}%'"))

    def finish(self):
        """Wait until all tasks and jobs are done, and let the control tool look at the whole deployment."""
        # On a fast computer the steps can leave no minute in which nothing disturbed the task of a tenant.
        wait_until("each tenant had a minute without a disturbance", lambda: all(due_minutes(self._records, tenant, time.time()) for tenant in ("acme", "beta")), 150)
        wait_until("all jobs are done", lambda: self._deployment.central("select count(*) from framework.jobs") == "0", 120, self._new.running["queue"])
        self._records.tasks_until = time.time()
        self._deployment.control("server:check")
        for program in [*self._new.running.values(), *(router for router, _ in self._deployment.routers.values())]:
            program.stop()

    def _database_of(self, tenant):
        return self._deployment.central(f"select database_name from framework.tenants where code = '{tenant}'")

    def orders(self, tenant):
        """Return how often each order number is in the database that the tenant has now."""
        lines = self._deployment.servers.query("east", self._database_of(tenant), "select number, count(*) from orders group by number").splitlines()
        return {int(number): int(count) for number, count in (line.split("|") for line in lines)}

    def _send_to_wrong_cell(self, cell):
        """Send a write of acme to a cell that does not serve it, as a router with old routes does."""
        token = next(keepsake.token for keepsake in self._traffic.keepsakes if keepsake.tenant == "acme")
        number = next(self._traffic.numbers)
        self._records.strays.append((number, cell.name, *ask_directly(cell.url, "acme", "POST", f"/orders/{number}", token)))
