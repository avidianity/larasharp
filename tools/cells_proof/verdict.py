"""Compare what the visitors saw, what the databases have and what the processes did."""

from collections import Counter
from itertools import groupby

from cells_proof.jobs import check_jobs, check_tasks
from cells_proof.story import Step

# Where the databases of a tenant are, in the order of the story.
CELLS = {"acme": ["cell-a", "cell-b", "cell-a", "cell-b"], "beta": ["cell-a", "cell-b"]}
EXPECTED = {"revoked": 401}
EXAMPLES = 3
NO_STEP = Step("no step", 0)


def _is_right(answer):
    return answer.status == EXPECTED.get(answer.kind, 200)


def _is_unclear(answer):
    return answer.status == 0 or answer.status >= 500 and not answer.is_refusal


def _result(answer):
    if answer.status:
        return str(answer.status)
    return "no answer" if answer.was_sent else "no connection"


def _may_fail(answer, step):
    # Only the dead router may fail, and only the requests that it had.
    if step.disturbs and step.disturbs.startswith("router"):
        return answer.router == step.disturbs and answer.status == 0
    if answer.is_refusal and answer.tenant in step.closes:
        return True
    return step.disturbs is not None and _is_unclear(answer)


def _is_heard(writes, end, events):
    """Whether a browser heard of one of these orders before a time."""
    made = {answer.number for answer in writes}
    return any(event["Number"] in made and time < end for time, event in events)


class Verdict:
    def __init__(self, traffic, records, journal, orders, leaks):
        self.problems = []
        self.lines = []
        self._answers = sorted(traffic.client.answers, key=lambda answer: answer.started)
        self._records = records
        self._orders = orders
        self._discarded = self._numbers("acme", records.discarded_database)
        if not self._discarded:
            self.problems.append("No write came between the move and the way back, so the proof shows nothing about discarded changes")
        for tenant in CELLS:
            self._check_writes(tenant)
            self._check_reads(tenant)
            self._check_owners(tenant)
            self._check_places(tenant)
            self._check_failures(tenant)
            self._check_closed_times(tenant)
        self._check_strays()
        self._check_keepsakes(traffic.keepsakes)
        self._check_listeners(traffic.listeners)
        problems, lines = check_jobs(journal, self._accepted_orders(), self._records)
        self._add(problems, lines)
        self._add(*check_tasks(journal, CELLS, records))
        self._add([f"The log {name} contains {', '.join(names)}" for name, names in sorted(leaks.items())], [])

    def summary(self):
        return self.lines

    def _add(self, problems, lines):
        self.problems += problems
        self.lines += lines

    def _require(self, bad, message):
        """Remember a problem when there are bad cases, with the first of them as an example."""
        bad = list(bad)
        if bad:
            self.problems.append(f"{message}: {len(bad)}, for example {', '.join(map(str, bad[:EXAMPLES]))}")

    def _numbers(self, tenant, database=None):
        """Return the numbers of the accepted writes of a tenant, or only those that one database took."""
        return {answer.number for answer in self._of(tenant, "write")
                if answer.status == 200 and database in (None, answer.body["database"])}

    def _of(self, tenant, *kinds):
        return [answer for answer in self._answers if answer.tenant == tenant and (not kinds or answer.kind in kinds)]

    def _discarded_of(self, tenant):
        return self._discarded if tenant == "acme" else set()

    def _accepted_orders(self):
        return {tenant: self._numbers(tenant) - self._discarded_of(tenant) for tenant in CELLS}

    def _check_writes(self, tenant):
        accepted, found = self._numbers(tenant), self._orders[tenant]
        discarded = self._discarded_of(tenant)
        lost = accepted - found.keys()
        # A visitor who got no clear answer does not know whether the write counts, so both are right.
        unclear = {answer.number for answer in self._of(tenant, "write") if _is_unclear(answer)}
        self._require(sorted(lost - discarded), f"Accepted writes of {tenant} are missing")
        self._require(sorted(discarded & found.keys()), f"Discarded writes of {tenant} are still there")
        self._require(sorted(number for number, count in found.items() if count > 1), f"Writes of {tenant} are there twice")
        self._require(sorted(found.keys() - accepted - unclear), f"Refused writes of {tenant} are there")
        self.lines.append(f"{tenant}: {len(accepted)} accepted writes, {len(accepted - lost)} found, {len(discarded)} discarded with the way back, "
                          f"{len(unclear)} without a clear answer")

    def _check_reads(self, tenant):
        # After the way back, the first database answers, and it never had the discarded orders.
        reads = [answer for answer in self._of(tenant, "read") if answer.status == 200
                 and (answer.number not in self._discarded_of(tenant) or answer.body["database"] == self._records.discarded_database)]
        self._require([answer.number for answer in reads if answer.body["count"] != 1], f"Reads of {tenant} did not find a write that was accepted before")

    def _places(self, tenant):
        """Return the cells and databases that answered for a tenant, in their order."""
        bodies = [answer.body for answer in self._of(tenant) if answer.status == 200 and "database" in answer.body]
        return [place for place, _ in groupby((body["cell"], body["database"]) for body in bodies)]

    def _check_places(self, tenant):
        """Require that the tenant had one database at a time, each in its cell, and never an earlier one again."""
        places = self._places(tenant)
        # A login names no database, but its cell must be the right one too.
        cells = [cell for cell, _ in groupby(answer.body.get("cell") for answer in self._of(tenant, "login", "read", "write") if answer.status == 200)]
        if cells != CELLS[tenant]:
            self.problems.append(f"{tenant} was served by these cells: {cells}")
        elif [cell for cell, _ in places] != CELLS[tenant]:
            self.problems.append(f"{tenant} was served in this order: {places}")
        elif tenant == "acme" and (places[0] != places[2] or len(set(places)) != 3):
            self.problems.append(f"The way back did not lead to the first database: {places}")

    def _check_owners(self, tenant):
        foreign = [answer.number for answer in self._of(tenant) if answer.status == 200 and answer.body.get("tenant", tenant) != tenant]
        self._require(foreign, f"{tenant} got the answer of another tenant")

    def _step_of(self, answer):
        """Return the step in which an answer came."""
        return next((step for step in self._records.steps if step.started <= answer.ended and answer.started <= step.ended), NO_STEP)

    def _check_failures(self, tenant):
        answers = self._of(tenant)
        failed = [(answer, self._step_of(answer)) for answer in answers if not _is_right(answer)]
        self.problems += [f"{answer.kind} of {tenant} got {_result(answer)} during: {step.name}. {answer.text[:100]}"
                          for answer, step in failed if not _may_fail(answer, step)]
        counts = Counter((step.name, _result(answer)) for answer, step in failed)
        self.lines.append(f"{tenant}: {len(answers)} requests, {len(failed)} without success" + "".join(
            f"; {count} x {result} ({step})" for (step, result), count in counts.items()))

    def _check_closed_times(self, tenant):
        """Measure for how long the visitors of a tenant were locked out."""
        for step in self._records.steps:
            during = [answer for answer in self._of(tenant) if step.started <= answer.started <= step.ended]
            refused = [answer for answer in during if answer.was_sent and not _is_right(answer)]
            if refused:
                self._check_opened(tenant, step.name, refused, during)

    def _check_opened(self, tenant, step, refused, during):
        opened = next((answer for answer in during if answer.started > refused[-1].started and answer.status == 200), None)
        if opened is None:
            self.problems.append(f"{tenant} was not open again at the end of: {step}")
        else:
            self.lines.append(f"{tenant}: closed for {opened.ended - refused[0].started:.1f} s ({step})")

    def _check_strays(self):
        """Require that a cell refuses the requests of a tenant that another cell has."""
        self._require([stray for stray in self._records.strays if stray[2] != 503 or stray[3] is None], "The wrong cell answered")
        self._require([number for number, *_ in self._records.strays if any(number in found for found in self._orders.values())], "The wrong cell wrote")
        self.lines.append(f"{len(self._records.strays)} requests to the wrong cell were refused")

    def _check_keepsakes(self, keepsakes):
        used = Counter()
        for answer in self._answers:
            if answer.kind in ("login", "revoked", "link") and _is_right(answer):
                used[answer.number, answer.kind] += 1
                if answer.kind == "link" and answer.text != keepsakes[answer.number].content:
                    self.problems.append(f"The link of {answer.tenant} from {keepsakes[answer.number].made} gave another file")
        unused = [f"{kind} of {keepsake.tenant} from {keepsake.made}" for number, keepsake in enumerate(keepsakes)
                  for kind in ("login", "revoked", "link") if not used[number, kind]]
        self._require(unused, "The traffic never tried")
        self.lines.append(f"{len(keepsakes)} logins, revoked tokens and links from before a step were used {used.total()} times")

    def _check_listeners(self, listeners):
        for tenant, listener in listeners.items():
            own = {answer.number for answer in self._of(tenant, "write")}
            heard = [event["Number"] for _, event in listener.events]
            self._require([number for number in heard if number not in own], f"{tenant} heard a broadcast of another tenant")
            self._check_heard_everywhere(tenant, listener.events)
            self.lines.append(f"{tenant}: {len(set(heard))} broadcasts heard, the WebSocket connected again {len(listener.closings)} times")

    def _check_heard_everywhere(self, tenant, events):
        """Require a broadcast of an order from each place of a tenant, before the tenant moved on."""
        writes = [answer for answer in self._of(tenant, "write") if answer.status == 200]
        stays = [list(stay) for _, stay in groupby(writes, lambda answer: (answer.body["cell"], answer.body["database"]))]
        ends = [stay[0].started for stay in stays[1:]] + [float("inf")]
        for number, (stay, end) in enumerate(zip(stays, ends)):
            if not _is_heard(stay, end, events):
                when = f"after move {number}" if number else "before its first move"
                self.problems.append(f"{tenant} heard no broadcast {when}, in {stay[0].body['cell']}")
