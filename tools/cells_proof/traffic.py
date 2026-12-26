"""The constant traffic of the proof: orders, reads, and everything that a visitor made before a step."""

from dataclasses import dataclass
import itertools
import threading
import time

from cells_proof.client import Client
from cells_proof.listener import Listener
from cells_proof.programs import Failure, wait_until

PAUSE = 0.12
WRITERS = 2


@dataclass(frozen=True)
class Keepsake:
    """What a visitor of a tenant has from before a step."""

    tenant: str
    made: str
    token: str
    revoked: str
    link: str
    content: str


class Traffic:
    def __init__(self, tenants, routers):
        self.client = Client(routers)
        self.keepsakes = []
        self.numbers = itertools.count(1)
        self.listeners = {tenant: Listener(tenant, routers) for tenant in tenants}
        self._tenants = tenants
        self._stopping = threading.Event()
        self._errors = []
        self._threads = []

    def start(self):
        for tenant in self._tenants:
            work = [(self._order, tenant)] * WRITERS + [(self._look_back, tenant)]
            self._threads += [threading.Thread(target=self._repeat, args=each, daemon=True) for each in work]
        for thread in [*self._threads, *self.listeners.values()]:
            thread.start()

    def end(self):
        """End the traffic, also after a failure."""
        self._stopping.set()
        for thread in self._threads:
            thread.join(60)
        for listener in self.listeners.values():
            listener.stop()

    def stop(self):
        self.end()
        self.check()

    def check(self):
        """Fail when a thread of the client itself broke, because the traffic would be thinner than it looks."""
        if self._errors:
            raise Failure(f"The traffic broke: {self._errors[0]!r}")

    def _repeat(self, work, tenant):
        try:
            for turn in itertools.count():
                if self._stopping.is_set():
                    return
                work(tenant, turn)
                self._stopping.wait(PAUSE)
        except Exception as error:  # The main thread reports it.
            self._errors.append(error)

    def _token(self, tenant):
        return next(keepsake.token for keepsake in self.keepsakes if keepsake.tenant == tenant)

    def _order(self, tenant, _):
        written = self.order(tenant)
        if written.status == 200:
            self.client.ask(tenant, "read", "GET", f"/orders/{written.number}", number=written.number, token=self._token(tenant))

    def order(self, tenant, hold=0):
        number = next(self.numbers)
        return self.client.ask(tenant, "write", "POST", f"/orders/{number}?hold={hold}", number=number, token=self._token(tenant))

    def _look_back(self, tenant, turn):
        """Use one thing from the past."""
        mine = [keepsake for keepsake in self.keepsakes if keepsake.tenant == tenant]
        keepsake = mine[turn // 3 % len(mine)]
        requests = (
            ("login", "/session", keepsake.token),
            ("revoked", "/session", keepsake.revoked),
            ("link", keepsake.link, None),
        )
        kind, path, token = requests[turn % 3]
        self.client.ask(tenant, kind, "GET", path, token=token, number=self.keepsakes.index(keepsake))

    def keep(self, tenant, made):
        """Sign in, upload a file and revoke a token, so that later steps can show that all this survives."""
        def need(kind, method, path, **options):
            found = []

            def is_answered():
                answer = self.client.ask(tenant, kind, method, path, **options)
                found[:] = [answer]
                if not (answer.status == 200 or answer.is_refusal):
                    raise Failure(f"{kind} of {tenant} got {answer.status}: {answer.text[:200]}")
                return answer.status == 200

            wait_until(f"{kind} works for {tenant}", is_answered, 30)
            return found[0].body

        token = need("sign in", "POST", "/session/7")["token"]
        revoked = need("sign in", "POST", "/session/8")["token"]
        need("revoke", "DELETE", "/session", token=revoked)
        content = f"{tenant} {made} {time.time()}"
        link = need("upload", "PUT", f"/uploads/{made.replace(' ', '-')}.txt", token=token, content=content)["link"]
        self.keepsakes.append(Keepsake(tenant, made, token, revoked, "/" + link.split("/", 3)[3], content))
