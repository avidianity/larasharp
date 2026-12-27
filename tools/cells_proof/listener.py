"""A browser that listens to the broadcasts of one tenant, and connects again when its WebSocket closes."""

import base64
import json
import os
import socket
import struct
import threading
import time

from services import HOST

TEXT, CLOSE, PING, PONG = 1, 8, 9, 10
READ_LIMIT = 10
PAUSE = 0.5


class Closed(Exception):
    """The other side closed the connection. The code is None when it did not say why."""

    def __init__(self, code=None):
        super().__init__(code)
        self.code = code


class Listener:
    """It has a thread and is not one: a private name of ours could otherwise replace one of `threading.Thread`."""

    def __init__(self, tenant, routers):
        self.tenant = tenant
        self.events = []
        self.closings = []
        self._routers = routers
        self._stopping = threading.Event()
        self._thread = threading.Thread(target=self._run, name=f"listener of {tenant}", daemon=True)

    def start(self):
        self._thread.start()

    def stop(self):
        self._stopping.set()
        self._thread.join(READ_LIMIT * 2)

    def _run(self):
        turn = 0
        while not self._stopping.is_set():
            names = sorted(self._routers)
            turn += 1
            try:
                self._listen(self._routers[names[turn % len(names)]][1])
            except Closed as closed:
                self.closings.append((time.time(), closed.code))
            except OSError:
                self.closings.append((time.time(), None))
            self._stopping.wait(PAUSE)

    def _listen(self, port):
        with socket.create_connection((HOST, port), timeout=READ_LIMIT) as connection, connection.makefile("rb") as stream:
            key = base64.b64encode(os.urandom(16)).decode("ascii")
            connection.sendall((
                f"GET /app/shop?protocol=7 HTTP/1.1\r\nHost: {self.tenant}.shop.test\r\nUpgrade: websocket\r\nConnection: Upgrade\r\n"
                f"Sec-WebSocket-Version: 13\r\nSec-WebSocket-Key: {key}\r\n\r\n").encode("ascii"))
            if b" 101 " not in stream.readline():
                raise Closed
            while stream.readline().strip():
                pass
            _write(connection, TEXT, json.dumps({"event": "pusher:subscribe", "data": {"channel": "orders"}}).encode("utf-8"))
            while not self._stopping.is_set():
                self._handle(connection, *_read(stream))

    def _handle(self, connection, kind, content):
        if kind == PING:
            _write(connection, PONG, content)
        elif kind == CLOSE:
            raise Closed(struct.unpack("!H", content[:2])[0] if len(content) > 1 else None)
        elif kind == TEXT:
            message = json.loads(content)
            if message["event"] == "pusher:ping":
                _write(connection, TEXT, b'{"event":"pusher:pong","data":{}}')
            elif message["event"] == "order.processed":
                data = message["data"]
                self.events.append((time.time(), json.loads(data) if isinstance(data, str) else data))


def _read(stream):
    first, second = _exactly(stream, 2)
    size = second & 127
    if size == 126:
        size = struct.unpack("!H", _exactly(stream, 2))[0]
    elif size == 127:
        size = struct.unpack("!Q", _exactly(stream, 8))[0]
    return first & 15, _exactly(stream, size)


def _exactly(stream, size):
    found = stream.read(size)
    if len(found) < size:
        raise Closed
    return found


def _write(connection, kind, content):
    # A client must mask what it sends, and the short length is enough for these messages.
    mask = os.urandom(4)
    masked = bytes(byte ^ mask[index % 4] for index, byte in enumerate(content))
    connection.sendall(bytes([128 | kind, 128 | len(content)]) + mask + masked)
