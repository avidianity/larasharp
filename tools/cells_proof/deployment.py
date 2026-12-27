"""The deployment of the proof: cells, routers and the control tool, as an operator runs them."""

import base64
import secrets
import time

from cells_proof.applications import environment
from cells_proof.client import get
from cells_proof.servers import free_port
from cells_proof.programs import Failure, wait_until
from services import HOST

SHARED_HOST = "api.shop.test"
ROUTER_RIGHTS = """
create role router login password '{password}';
grant usage on schema framework to router;
grant select (id, name, version_line, api_url, status) on framework.cells to router;
grant select (id, revision) on framework.cell_routing to router;
grant select (id, cell_id, code, status) on framework.tenants to router;
grant select (tenant_id, hostname) on framework.tenant_hostnames to router;
grant select (tenant_id, key, expires_at) on framework.tenant_keys to router;
grant select, insert, update, delete on framework.cell_instances to router;
"""
# A worker is killed during a job in the story. Its job must run again after this time, and the default is 90 seconds.
RETRY_AFTER = 15
WORK = ("queue:work", "--tries=3", "--timeout=10", "--sleep=1")
START_LIMIT = 60
MINUTE = 60


def _clock(moment):
    return time.strftime("%H:%M", time.gmtime(moment))


class Cell:
    """One cell: its login, its settings, and the processes that run now."""

    def __init__(self, name, server, password):
        self.name = name
        self.server = server
        self.password = password
        self.login = None
        self.version = None
        self.url = None
        self.running = {}


class Deployment:
    def __init__(self, programs, applications, servers, folder):
        self.programs = programs
        self.applications = applications
        self.servers = servers
        self.journal = folder / "journal"
        # The processes of all cells share the folder with the uploaded files, as they would share a network drive.
        self._shared = folder / "shared"
        self._tools = servers.write_tools(folder / "postgres-tools")
        for path in (self.journal, self._shared):
            path.mkdir()
        self.cells = {name: Cell(name, server, self._password(name)) for name, server in (("cell-a", "central"), ("cell-b", "east"))}
        self.routers = {}
        self._control_password = self._password("control")
        self._router_password = self._password("router")
        self._application = self._application_settings()

    def _password(self, name):
        return self.programs.secrets.add(f"the password of {name}", secrets.token_hex(24))

    def _key(self, name):
        return self.programs.secrets.add(name, secrets.token_hex(32))

    def _database(self, login, password):
        return {
            "DB_CONNECTION": "pgsql", "DB_HOST": HOST, "DB_PORT": str(self.servers.ports["central"]),
            "DB_DATABASE": "shop", "DB_USERNAME": login, "DB_PASSWORD": password, "DB_SSLMODE": "disable",
        }

    @staticmethod
    def _hosts():
        return {"TENANCY_SHARED_HOSTS": SHARED_HOST, "FILESYSTEM_URL": f"https://{SHARED_HOST}/files/"}

    def _application_settings(self):
        return self._hosts() | {
            "APP_ENV": "production", "APP_NAME": "Shop", "APP_MULTI_SERVER": "true", "MAINTENANCE_DRIVER": "cache",
            "APP_KEY": "base64:" + self.programs.secrets.add("APP_KEY", base64.b64encode(secrets.token_bytes(32)).decode("ascii")),
            "JWT_SECRET": self._key("JWT_SECRET"), "FILESYSTEM_KEY": self._key("FILESYSTEM_KEY"),
            "BROADCAST_CONNECTION": "websocket", "BROADCAST_WEBSOCKET_KEY": "shop",
            "BROADCAST_WEBSOCKET_SECRET": self._key("BROADCAST_WEBSOCKET_SECRET"),
            "QUEUE_CONNECTION": "database", "DB_QUEUE_RETRY_AFTER": str(RETRY_AFTER),
            "CACHE_STORE": "redis", "REDIS_CONNECTION": f"{HOST}:{self.servers.ports['redis']}",
            "FILESYSTEM_DISK": "local", "FILESYSTEM_SHARED": "true", "LOG_CHANNEL": "stderr", "LOG_STACK": "stderr", "LOG_LEVEL": "info",
            "LOG_DAILY_DAYS": "14", "MAIL_MAILER": "log", "RATE_LIMIT_PER_MINUTE": "1000000",
            "OTEL_ENABLED": "false", "OTEL_EXPORTER_OTLP_ENDPOINT": "http://127.0.0.1:4317",
            "JOURNAL_DIR": str(self.journal), "DAILY_AT": _clock(time.time() + 12 * 60 * MINUTE),
        }

    def plan_daily_task(self):
        """Start the schedulers again with a time for the daily task that is still ahead when they all run, and return this time."""
        due = (time.time() + START_LIMIT) // MINUTE * MINUTE + MINUTE
        self._application["DAILY_AT"] = _clock(due)
        for cell in self.cells.values():
            cell.running["schedule"].stop()
            cell.running["schedule"] = self.start_process(cell, "schedule", cell.version)
        for cell in self.cells.values():
            wait_until(f"the scheduler of {cell.name} runs again", lambda: self.runs(cell, "schedule", cell.version), START_LIMIT, cell.running["schedule"])
        if time.time() >= due:
            raise Failure("The schedulers needed so long to start again that the time of the daily task passed")
        return due

    def _tenant_server(self, cell):
        return {} if cell.server == "central" else {"TENANCY_DB_HOST": HOST, "TENANCY_DB_PORT": str(self.servers.ports[cell.server])}

    def _cell_settings(self, cell):
        return self._application | self._database(cell.login, cell.password) | self._tenant_server(cell) | {
            "APP_INSTANCE": cell.name, "TENANCY_DB_USERNAME": cell.login, "TENANCY_DB_PASSWORD": cell.password,
        }

    def _owner_settings(self):
        """The settings of the application with the login that owns the central tables."""
        return self._application | self._database("control", self._control_password)

    def application(self, version, *arguments, cell=None, owner=False, limit=120):
        """Run a command of the application in the folder of its release, and return what it wrote."""
        settings = (self._owner_settings() if owner else {}) if cell is None else self._cell_settings(cell)
        if cell and owner:
            settings |= self._owner_settings()
        name = f"shop-{version}"
        return self.programs.run(f"{cell.name if cell else 'shop'} {version} {arguments[0]}", self.applications.command(name, *arguments),
                                 environment(settings), self.applications.program(name), limit)

    def describe(self, version):
        """Write the description of a version to a file, and return its path."""
        path = self.journal.parent / f"shop-{version}.json"
        path.write_text(self.application(version, "cell:describe", owner=True), encoding="utf-8")
        return path

    def start_control(self, *arguments):
        east = f"postgresql://control:{self._control_password}@{HOST}:{self.servers.ports['east']}"
        settings = self._database("control", self._control_password) | {
            "CONTROL_SERVER_EAST": east, "TENANCY_SHARED_HOSTS": SHARED_HOST,
            "CONTROL_POSTGRES_TOOLS": str(self._tools), "CONTROL_DUMP_FOLDER": str(self.servers.dumps),
            **{f"CONTROL_CELL_{name.upper().replace('-', '_')}_PASSWORD": cell.password for name, cell in self.cells.items()},
        }
        return self.programs.start(f"control {arguments[0]}", self.applications.command("control", *arguments),
                                   environment(settings), self.applications.program("control"))

    def control(self, *arguments, limit=120):
        return self.start_control(*arguments).finish(limit)

    def central(self, sql):
        return self.servers.query("central", "shop", sql)

    def prepare_central(self):
        """Create the login of the control tool, the central database and its tables."""
        for server in ("central", "east"):
            self.servers.query(server, "postgres", f"create role control login createdb createrole password '{self._control_password}'")
        self.servers.query("central", "postgres", "create database shop owner control")
        self.application("1.0.0", "migrate", owner=True)

    def create_cell(self, name, version):
        cell = self.cells[name]
        cell.url = f"http://{HOST}:{free_port()}"
        options = [f"--url={cell.url}", f"--description={self.describe(version)}"]
        if cell.server != "central":
            options.append(f"--server={HOST}:{self.servers.ports[cell.server]}")
        creation = self.start_control("cell:create", name, "--unnamed-stopped", *options)
        cell.login = creation.wait_for(r"DB_USERNAME=(\w+)", START_LIMIT)[1]
        cell.version = version
        for role in ("serve", "queue", "schedule"):
            cell.running[role] = self.start_process(cell, role, version)
        creation.finish(START_LIMIT)

    def start_process(self, cell, role, version, url=None):
        command = {"serve": ("serve", "--urls", url or cell.url), "queue": WORK, "schedule": ("schedule:work",)}[role]
        return self.programs.start(f"{cell.name} {version} {role}", self.applications.command(f"shop-{version}", *command),
                                   environment(self._cell_settings(cell)), self._shared)

    def replace_process(self, cell, role, version):
        """Start the new process, wait until the cell knows it, and stop the old one with SIGTERM."""
        old = cell.running[role]
        cell.running[role] = self.start_process(cell, role, version)
        wait_until(f"a {role} process of version {version} runs in {cell.name}", lambda: self.runs(cell, role, version), START_LIMIT, cell.running[role])
        old.stop()

    def runs(self, cell, role, version):
        return self.central(
            "select count(*) from framework.cell_instances instances join framework.cells cells on cells.id = instances.cell_id "
            f"where cells.name = '{cell.name}' and instances.role = '{role}' and instances.version = '{version}'") != "0"

    def create_tenant(self, code, cell):
        self.control("tenant:create", code, f"--cell={cell.name}", f"--hostname={code}.shop.test")
        self.application(cell.version, "tenant:create", code, f"--hostname={code}.shop.test", cell=cell)

    def open_jobs(self):
        """Return how many jobs of each tenant are not done."""
        lines = self.central("select tenants.code, count(jobs) from framework.tenants tenants left join framework.jobs jobs "
                             "on jobs.payload ->> 'isolation' = tenants.id::text group by tenants.code").splitlines()
        return {tenant: int(count) for tenant, count in (line.split("|") for line in lines)}

    def allow_moves(self):
        logins = ", ".join(cell.login for cell in self.cells.values())
        self.central(f"grant {logins} to control with admin true, inherit true, set true")
        self.servers.query("east", "postgres", f"grant {self.cells['cell-b'].login} to control with admin true, inherit true, set true")

    def move(self, code, target, limit=180):
        """Move a tenant, and run the command that the control tool asks for in the new cell."""
        moving = self.start_control("tenant:move", code, f"--to={target.name}")
        asked = moving.wait_for(r"cell:prepare ([\w-]+)|is done\.", limit)
        if asked[1]:
            self.application(target.version, "cell:prepare", asked[1], cell=target)
        moving.finish(limit)

    def create_router_login(self):
        for statement in ROUTER_RIGHTS.format(password=self._router_password).strip().splitlines():
            self.central(statement)

    def start_router(self, name):
        """Start a router, and give it to the visitors when it says that it is ready, as a load balancer does."""
        port = free_port()
        settings = self._database("router", self._router_password) | self._hosts()
        router = self.programs.start(name, self.applications.command("router", "--urls", f"http://{HOST}:{port}"),
                                     environment(settings), self.applications.program("router"))
        router.wait_for("Application started", START_LIMIT)
        wait_until(f"{name} is ready", lambda: get(f"http://{HOST}:{port}/health/ready") == 200, START_LIMIT, router)
        self.routers[name] = (router, port)

    def check_running(self):
        """Fail when a process ended that should run."""
        expected = [program for cell in self.cells.values() for program in cell.running.values()]
        for program in [*expected, *(router for router, _ in self.routers.values())]:
            if program.ended():
                raise Failure(f"{program.name} ended with code {program.process.returncode}", program)

    def journal_lines(self):
        """Return what the processes of the application wrote down: time, event, tenant, subject, cell, version, process."""
        return [line.split() for path in sorted(self.journal.glob("*.journal")) for line in path.read_text(encoding="utf-8").splitlines()]
