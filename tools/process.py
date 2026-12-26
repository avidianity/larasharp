"""Run commands of the checks, and stop them together with everything that they started."""

import os
import signal
import subprocess
import sys

# A stopped command may still have to remove several containers on a busy machine.
CLEANUP_LIMIT = 600


def run(command, cwd, env=None):
    subprocess.run(command, cwd=cwd, env=env, check=True)


def require(condition, message):
    if not condition:
        sys.exit(message)


def start(command, **options):
    """Start a command in its own process group, so that the whole group can be stopped."""
    if os.name == "nt":
        return subprocess.Popen(list(command), creationflags=subprocess.CREATE_NEW_PROCESS_GROUP, **options)
    return subprocess.Popen(list(command), start_new_session=True, **options)


def kill_process_tree(process):
    """Kill a started process together with every descendant in its process group."""
    if os.name == "nt":
        subprocess.run(
            ["taskkill", "/T", "/F", "/PID", str(process.pid)],
            stdout=subprocess.DEVNULL,
            stderr=subprocess.DEVNULL,
            check=False,
        )
    else:
        try:
            os.killpg(process.pid, signal.SIGKILL)
        except ProcessLookupError:
            pass
    if process.poll() is None:
        process.kill()
    process.wait()


def run_stoppable(command, cleanup_limit=CLEANUP_LIMIT, **options):
    """Run a command. When this process must stop, let the command clean up first, and then kill what is left of it."""
    process = start(command, **options)
    try:
        returncode = process.wait()
    except BaseException:
        _stop(process, cleanup_limit)
        raise
    if returncode:
        raise subprocess.CalledProcessError(returncode, list(command))


def _stop(process, cleanup_limit):
    try:
        process.send_signal(signal.CTRL_BREAK_EVENT if os.name == "nt" else signal.SIGTERM)
        process.wait(cleanup_limit)
    except (OSError, subprocess.TimeoutExpired):
        pass
    finally:
        kill_process_tree(process)


def exit_on_stop_signals():
    """Leave through the usual cleanup when another process, or a closed terminal, stops this one."""
    signals = [getattr(signal, name) for name in ("SIGTERM", "SIGHUP", "SIGBREAK") if hasattr(signal, name)]

    def leave(signum, frame):
        # A second signal must not interrupt the cleanup.
        for number in signals:
            signal.signal(number, lambda *_: None)
        raise SystemExit(128 + signum)

    for number in signals:
        # Under nohup the terminal may close.
        if signal.getsignal(number) != signal.SIG_IGN:
            signal.signal(number, leave)
