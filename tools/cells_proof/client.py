"""A client that uses all routers, and remembers each answer."""

from dataclasses import dataclass, field
import http.client
import json
import select
import threading
import time
import urllib.error
import urllib.request

from services import HOST

ANSWER_LIMIT = 20


@dataclass(frozen=True)
class Answer:
    """What one attempt to send a request led to. The status 0 means that no complete answer came."""

    tenant: str
    kind: str
    number: int
    router: str
    started: float
    ended: float
    status: int
    was_sent: bool = True
    retry_after: str | None = None
    text: str = ""
    body: dict = field(default_factory=dict)

    @property
    def is_refusal(self):
        """Whether this is the answer that a closed tenant must give."""
        return self.status == 503 and self.retry_after is not None


class Client:
    """Sends requests to the routers by turns. When one does not take the connection, another one gets the request."""

    def __init__(self, routers):
        self._routers = routers
        self._local = threading.local()
        self._lock = threading.Lock()
        self._turn = 0
        self.answers = []

    def _next(self):
        with self._lock:
            self._turn += 1
            names = sorted(self._routers)
            return [names[(self._turn + offset) % len(names)] for offset in range(len(names))]

    def ask(self, tenant, kind, method, path, *, number=0, token=None, content=None, host=None):
        headers = {"Host": host or f"{tenant}.shop.test"} | ({"Authorization": f"Bearer {token}"} if token else {})
        for router in self._next():
            answer = self._send(router, (tenant, kind, number), method, path, headers, content)
            self.answers.append(answer)
            if answer.was_sent:
                break
        return answer

    def _send(self, router, subject, method, path, headers, content):
        connections = self._local.__dict__.setdefault("connections", {})
        port = self._routers[router][1]
        connection = connections.pop(router, None)
        started, was_sent = time.time(), False
        try:
            if connection is None or _is_dropped(connection):
                connection = http.client.HTTPConnection(HOST, port, timeout=ANSWER_LIMIT)
                connection.connect()
            was_sent = True
            connection.request(method, path, content, headers)
            response = connection.getresponse()
            text = response.read().decode("utf-8", "replace")
        except (OSError, http.client.HTTPException):
            return Answer(*subject, router, started, time.time(), 0, was_sent)
        if not response.will_close:
            connections[router] = connection
        return Answer(*subject, router, started, time.time(), response.status, True, response.headers.get("Retry-After"), text, _object(text))


def get(url):
    """Return the status that an address answers."""
    try:
        with urllib.request.urlopen(url, timeout=ANSWER_LIMIT) as response:
            return response.status
    except urllib.error.HTTPError as error:
        return error.code


def ask_directly(url, tenant, method, path, token=None):
    """Send a request to one cell, as a router with wrong routes does, and return its status and its Retry-After."""
    connection = http.client.HTTPConnection(url.removeprefix("http://"), timeout=ANSWER_LIMIT)
    try:
        connection.request(method, path, headers={"Host": f"{tenant}.shop.test"} | ({"Authorization": f"Bearer {token}"} if token else {}))
        response = connection.getresponse()
        response.read()
        return response.status, response.headers.get("Retry-After")
    finally:
        connection.close()


def _is_dropped(connection):
    """Whether the server closed an idle connection. Browsers and HTTP libraries look at this too, before they use it again."""
    return bool(select.select([connection.sock], [], [], 0)[0])


def _object(text):
    try:
        found = json.loads(text)
    except ValueError:
        return {}
    return found if isinstance(found, dict) else {}
