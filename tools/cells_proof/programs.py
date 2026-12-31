"""Start and stop the programs of the proof, and keep what they write."""

import itertools
import re
import signal
import subprocess
import threading
import time

from process import kill_process_tree, start

LAST_LINES = 25


class Failure(Exception):
    """The proof failed. The program is the one whose log explains it."""

    def __init__(self, message, program=None):
        super().__init__(message)
        self.program = program


class Secrets:
    """The passwords and keys of one run. No output may contain them."""

    def __init__(self):
        self._values = {}

    def add(self, name, value):
        self._values[name] = value
        return value

    def hide(self, text):
        for name, value in self._values.items():
            text = text.replace(value, f"<{name}>")
        return text

    def names_in(self, text):
        return [name for name, value in self._values.items() if value in text]


class Program:
    """One started process with a log file of its own."""

    def __init__(self, name, process, log):
        self.name = name
        self.process = process
        self.log = log

    def text(self):
        return self.log.read_text(encoding="utf-8", errors="replace")

    def find(self, pattern):
        return re.search(pattern, self.text())

    def ended(self):
        return self.process.poll() is not None

    def wait_for(self, pattern, limit):
        """Wait until the program writes a line that matches, and return the match."""
        def look():
            # The end is read first, because the program can write its last line just before it.
            has_ended = self.ended()
            found = self.find(pattern)
            if has_ended and not found:
                raise Failure(f"{self.name} ended with code {self.process.returncode} before it wrote {pattern!r}", self)
            return found

        return wait_until(f"{self.name} writes {pattern!r}", look, limit, self)

    def finish(self, limit):
        """Wait until the program ends by itself, and return its output."""
        wait_until(f"{self.name} ends", self.ended, limit, self)
        if self.process.returncode:
            raise Failure(f"{self.name} ended with code {self.process.returncode}", self)
        return self.text()

    def stop(self, limit=60):
        """Ask the program to stop, as a deployment tool does, and require that it ends well."""
        if self.ended():
            raise Failure(f"{self.name} had already ended with code {self.process.returncode}", self)
        self.process.send_signal(signal.SIGTERM)
        self.finish(limit)

    def kill(self):
        kill_process_tree(self.process)


class Programs:
    """All programs of one run."""

    def __init__(self, folder, secrets):
        self.secrets = secrets
        self._folder = folder
        self._folder.mkdir()
        self._lock = threading.Lock()
        self._sequence = itertools.count()
        self._started = []

    def start(self, name, command, env, cwd):
        with self._lock:
            number = next(self._sequence)
        log = self._folder / f"{number:03}-{re.sub(r'[^\w.-]+', '-', name)}.log"
        with log.open("wb") as output:
            process = start(command, stdin=subprocess.DEVNULL, stdout=output, stderr=subprocess.STDOUT, env=env, cwd=cwd)
        program = Program(name, process, log)
        with self._lock:
            self._started.append(program)
        return program

    def run(self, name, command, env, cwd, limit=120):
        """Run a command to its end, and return what it wrote."""
        return self.start(name, command, env, cwd).finish(limit)

    def leaks(self):
        """Return which logs contain which secrets."""
        with self._lock:
            started = list(self._started)
        return {program.log.name: names for program in started if (names := self.secrets.names_in(program.text()))}

    def last_lines(self, program):
        lines = program.text().splitlines()[-LAST_LINES:]
        return self.secrets.hide("\n".join(f"  | {line}" for line in lines))

    def close(self):
        with self._lock:
            started = list(self._started)
        for program in started:
            if not program.ended():
                program.kill()


def wait_until(what, look, limit, program=None):
    """Ask again until the answer is true, and return it. Fail when the limit in seconds is over."""
    deadline = time.monotonic() + limit
    while not (found := look()):
        if time.monotonic() > deadline:
            raise Failure(f"Waited {limit} seconds, but not: {what}", program)
        time.sleep(0.1)
    return found
