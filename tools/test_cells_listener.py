"""Check that the listener of the cells proof hears a broadcast, answers a ping, and connects again after a close."""

import json
import socket
import struct
import time
import unittest

from cells_proof.listener import CLOSE, PING, PONG, TEXT, Listener
from services import HOST

TIMEOUT = 10


def frame(kind, content):
    return bytes([128 | kind, len(content)]) + content


class ListenerTests(unittest.TestCase):
    def setUp(self):
        self.server = socket.create_server((HOST, 0))
        self.server.settimeout(TIMEOUT)
        self.addCleanup(self.server.close)
        self.listener = Listener("acme", {"router-1": (None, self.server.getsockname()[1])})

    def accept(self):
        connection, _ = self.server.accept()
        connection.settimeout(TIMEOUT)
        self.addCleanup(connection.close)
        stream = connection.makefile("rb")
        self.addCleanup(stream.close)
        while stream.readline().strip():
            pass
        connection.sendall(b"HTTP/1.1 101 Switching Protocols\r\n\r\n")
        self.assertEqual("pusher:subscribe", json.loads(self.read(stream, TEXT))["event"])
        return connection, stream

    def read(self, stream, kind):
        first, second = stream.read(2)
        self.assertEqual(kind, first & 15)
        mask = stream.read(4)
        return bytes(byte ^ mask[index % 4] for index, byte in enumerate(stream.read(second & 127)))

    def wait_for(self, found):
        deadline = time.monotonic() + TIMEOUT
        while not found() and time.monotonic() < deadline:
            time.sleep(0.01)
        self.assertTrue(found())

    def test_it_hears_broadcasts_and_connects_again(self):
        self.listener.start()
        connection, stream = self.accept()
        connection.sendall(frame(PING, b"here"))
        self.assertEqual(b"here", self.read(stream, PONG))
        connection.sendall(frame(TEXT, b'{"event":"order.processed","data":{"Number":7}}'))
        self.wait_for(lambda: self.listener.events)
        self.assertEqual({"Number": 7}, self.listener.events[0][1])
        connection.sendall(frame(CLOSE, struct.pack("!H", 4200)))
        self.wait_for(lambda: self.listener.closings)
        self.assertEqual(4200, self.listener.closings[0][1])
        again, _ = self.accept()
        self.listener._stopping.set()
        again.sendall(frame(CLOSE, b""))
        self.listener.stop()
        self.assertFalse(self.listener._thread.is_alive())


if __name__ == "__main__":
    unittest.main()
