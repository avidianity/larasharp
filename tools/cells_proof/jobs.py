"""Check the jobs and the tasks of the schedule with the journal that the processes wrote."""

from collections import Counter, defaultdict
from dataclasses import dataclass
from itertools import combinations
import math
from time import gmtime, strftime

# After the central database is back, a process can meet one more dead connection in its pool.
AFTERMATH = 5
MINUTE = 60


@dataclass
class Run:
    """One attempt to run a job. Without an end, the attempt broke off."""

    number: int
    cell: str
    process: str
    started: float
    ended: float | None = None


def _runs(journal, name):
    runs = defaultdict(list)
    for time, event, _, subject, cell, _, process in sorted(journal, key=lambda line: int(line[0])):
        if event == f"{name}-start":
            runs[int(subject)].append(Run(int(subject), cell, process, int(time) / 1000))
        elif event == f"{name}-end":
            run = next(run for run in reversed(runs[int(subject)]) if run.process == process)
            run.ended = int(time) / 1000
    return runs


def _broke_off(runs, records):
    """Return the numbers whose first attempt may be followed by another one: its process was killed, or it lost the central database."""
    lost = [step for step in records.steps if step.disturbs == "the central database"]
    return {number for number, tries in runs.items() if number == records.killed_job
            or any(step.started <= (run.ended or run.started) and run.started <= step.ended + AFTERMATH for step in lost for run in tries)}


def check_jobs(journal, orders, records):
    accepted = set().union(*orders.values())
    in_new_version = {int(line[3]) for line in journal if line[1] == "job-end" and line[5].startswith("1.1.")}
    jobs = _runs(journal, "job")
    problems, lines = [], []
    for name, runs, expected in (("job", jobs, accepted), ("receipt", _runs(journal, "receipt"), in_new_version & accepted)):
        problems += [*_check_ends(name, runs, expected), *_check_repeats(name, runs, records), *_check_overlaps(name, runs, journal)]
        lines.append(_summary(name, runs))
    if records.killed_job and len(jobs[records.killed_job]) < 2:
        problems.append("The job of the killed worker did not run again")
    return problems, lines


def _check_ends(name, runs, expected):
    never = sorted(number for number in expected if not any(run.ended for run in runs.get(number, ())))
    return _problem(name, never, "never ran to its end")


def _check_repeats(name, runs, records):
    return _problem(name, sorted(_repeated(runs) - _broke_off(runs, records)), "ran again without a reason")


def _check_overlaps(name, runs, journal):
    return [f"The {name} of order {first.number} ran in two cells at the same time" for tries in runs.values() for first, second in combinations(tries, 2)
            if first.cell != second.cell and second.started < (first.ended or _last_sign(journal, first))]


def _problem(name, numbers, what):
    return [f"The {name} of {len(numbers)} orders {what}, for example {numbers[:3]}"] if numbers else []


def _repeated(runs):
    return {number for number, tries in runs.items() if len(tries) > 1}


def _summary(name, runs):
    cells = Counter(run.cell for tries in runs.values() for run in tries)
    places = ", ".join(f"{count} in {cell}" for cell, count in sorted(cells.items()))
    return f"{name}: {cells.total()} runs for {len(runs)} orders, {len(_repeated(runs))} ran again; {places}"


def _last_sign(journal, run):
    return max(int(line[0]) for line in journal if line[6] == run.process and line[4] == run.cell) / 1000


def check_tasks(journal, tenants, records):
    """Require that the daily task ran once for each tenant, and the task of each minute once in each minute that no step disturbed."""
    daily = Counter(line[2] for line in journal if line[1] == "daily")
    minutes = Counter((line[2], line[3]) for line in journal if line[1] == "minute")
    due = {tenant: _due_minutes(records, tenant) for tenant in tenants}
    problems = [f"The daily task of {tenant} ran {daily[tenant]} times" for tenant in tenants if daily[tenant] != 1]
    problems += [f"The task of the minute {minute} ran {count} times for {tenant}" for (tenant, minute), count in minutes.items() if count > 1]
    problems += _check_due(due, minutes)
    return problems, [f"The daily task ran once for each tenant, and the task of each minute {minutes.total()} times. "
                      f"{sum(map(len, due.values()))} of them were due while nothing disturbed them"]


def _check_due(due, minutes):
    never = [f"The task of each minute was never due for {tenant}, so the proof shows nothing about it" for tenant, times in due.items() if not times]
    return never + [f"The task of the minute {minute} did not run for {tenant}" for tenant, times in due.items() for minute in times if not minutes[tenant, minute]]


def _due_minutes(records, tenant):
    """Return the minutes in which the task of a tenant had to run. A closed tenant gets it later, and an outage of the central database skips it."""
    first = math.ceil(records.tasks_from / MINUTE) * MINUTE
    return [strftime("%H:%M", gmtime(minute)) for minute in range(first, math.floor(records.tasks_until - AFTERMATH) + 1, MINUTE)
            if not any(tenant in step.closes and step.started - AFTERMATH <= minute <= step.ended + AFTERMATH for step in records.steps)]
