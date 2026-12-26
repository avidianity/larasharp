"""Check that the proof of the cells notices each kind of mistake. A verdict that never fails would prove nothing."""

import itertools
from types import SimpleNamespace
import unittest

from cells_proof.client import Answer
from cells_proof.story import Records, Step
from cells_proof.verdict import Verdict

PLACES = {"acme": [("cell-a", "acme"), ("cell-b", "acme_2"), ("cell-a", "acme"), ("cell-b", "acme_3")], "beta": [("cell-a", "beta"), ("cell-b", "beta_2")]}
DISCARDED = 2
KILLED = 4
# The stops of the story: each write comes ten seconds after the one before, and each step is between two writes.
PACE = 10


class VerdictTests(unittest.TestCase):
    def setUp(self):
        self.answers, self.journal, self.orders, self.leaks = [], [], {}, {}
        self.records = Records(steps=[Step("move", 11, 19, closes=("acme",)), Step("kill a router", 41, 49, disturbs="router-2")],
                               strays=[(99, "cell-a", 503, "1")], killed_job=KILLED, discarded_database="acme_2")
        number = itertools.count(1)
        for tenant, places in PLACES.items():
            self.orders[tenant] = {next(number): 1 for _ in places}
            for order, (cell, database) in zip(self.orders[tenant], places):
                self.add_order(order, tenant, cell, database)
        del self.orders["acme"][DISCARDED]
        self.run_job(KILLED, "cell-b", "another", KILLED * PACE + 5, KILLED * PACE + 6)
        self.keepsakes = [SimpleNamespace(tenant=tenant, made="the start", content="text") for tenant in PLACES]
        self.use_keepsakes()
        self.listeners = {tenant: SimpleNamespace(events=[(0, {"Number": number})], closings=[]) for tenant, number in (("acme", 1), ("beta", 5))}
        self.journal += [(1, "daily", tenant, "-", "cell-a", "1.0.0", "schedule") for tenant in PLACES]

    def add_order(self, number, tenant, cell, database):
        for kind in ("write", "read"):
            self.answer(kind, number, tenant=tenant, body={"cell": cell, "database": database, "count": 1})
        self.run_job(number, cell, f"queue-{cell}", number * PACE + 1, None if number == KILLED else number * PACE + 2)

    def use_keepsakes(self):
        for index, keepsake in enumerate(self.keepsakes):
            for kind, status in (("login", 200), ("revoked", 401), ("link", 200)):
                self.answer(kind, index, tenant=keepsake.tenant, status=status, at=70, text="text")
            # Each step ends when the visitors get their answers again.
            for step in self.records.steps:
                self.answer("login", index, tenant=keepsake.tenant, at=step.ended - 0.5)

    def answer(self, kind, number, *, tenant="acme", at=None, status=200, router="router-1", **options):
        at = number * PACE if at is None else at
        self.answers.append(Answer(tenant, kind, number, router, at, at + 0.1, status, **options))

    def run_job(self, number, cell, process, started, ended):
        for event, time in (("job-start", started), ("job-end", ended)):
            if time:
                self.journal.append((int(time * 1000), event, "acme", number, cell, "1.0.0", process))

    def problems(self):
        traffic = SimpleNamespace(client=SimpleNamespace(answers=self.answers), keepsakes=self.keepsakes, listeners=self.listeners)
        journal = [tuple(map(str, line)) for line in self.journal]
        return Verdict(traffic, self.records, journal, self.orders, self.leaks).problems

    def assert_problem(self, expected):
        problems = self.problems()
        self.assertEqual(1, len(problems), problems)
        self.assertIn(expected, problems[0])

    def test_a_good_run_has_no_problem(self):
        self.assertEqual([], self.problems())

    def test_a_lost_write_is_a_problem(self):
        del self.orders["beta"][5]
        self.assert_problem("Accepted writes of beta are missing: 1, for example 5")

    def test_a_write_that_is_there_twice_is_a_problem(self):
        self.orders["acme"][1] = 2
        self.assert_problem("Writes of acme are there twice")

    def test_a_discarded_write_must_be_gone(self):
        self.orders["acme"][DISCARDED] = 1
        self.assert_problem("Discarded writes of acme are still there")

    def test_a_refused_write_must_not_be_there(self):
        self.answer("write", 50, at=15, status=503, retry_after="1")
        self.orders["acme"][50] = 1
        self.assert_problem("Refused writes of acme are there")

    def test_a_write_without_an_answer_may_be_there(self):
        self.answer("write", 50, at=45, status=0, router="router-2")
        self.orders["acme"][50] = 1
        self.assertEqual([], self.problems())

    def test_a_closed_tenant_may_only_refuse(self):
        self.answer("read", 50, at=15, status=503, retry_after="1")
        self.assertEqual([], self.problems())
        self.answer("read", 50, at=16, status=503)
        self.assert_problem("read of acme got 503 during: move")

    def test_the_move_of_one_tenant_must_not_close_another(self):
        self.answer("read", 50, tenant="beta", at=15, status=503, retry_after="1")
        self.assert_problem("read of beta got 503 during: move")

    def test_a_failure_outside_of_every_step_is_a_problem(self):
        self.answer("read", 50, at=35, status=503, retry_after="1")
        self.assert_problem("read of acme got 503 during: no step")

    def test_only_the_dead_router_may_fail(self):
        self.answer("read", 50, at=45, status=0, router="router-1")
        self.assert_problem("read of acme got no answer during: kill a router")

    def test_a_tenant_that_stays_closed_is_a_problem(self):
        self.records.steps[0].ended = 11.9
        self.answer("read", 50, at=11.5, status=503, retry_after="1")
        self.assert_problem("acme was not open again at the end of: move")

    def test_an_answer_from_the_old_database_is_a_problem(self):
        self.answer("read", 1, at=45, body={"cell": "cell-b", "database": "acme_2", "count": 1})
        self.assert_problem("acme was served in this order")

    def test_an_answer_of_another_tenant_is_a_problem(self):
        self.answer("login", 0, at=75, body={"tenant": "beta"})
        self.assert_problem("acme got the answer of another tenant")

    def test_the_way_back_must_lead_to_the_first_database(self):
        self.answers = [answer if answer.number != 3 or "database" not in answer.body
                        else Answer("acme", answer.kind, 3, "router-1", answer.started, answer.ended, 200, body=answer.body | {"database": "acme_4"})
                        for answer in self.answers]
        self.assert_problem("The way back did not lead to the first database")

    def test_the_wrong_cell_must_refuse(self):
        self.records.strays.append((98, "cell-b", 200, None))
        self.assert_problem("The wrong cell answered")

    def test_a_revoked_token_must_stay_revoked(self):
        self.answer("revoked", 0, at=75)
        self.assert_problem("revoked of acme got 200")

    def test_a_link_must_give_its_own_file(self):
        self.answer("link", 0, at=75, text="other")
        self.assert_problem("gave another file")

    def test_a_job_that_never_ended_is_a_problem(self):
        self.journal = [line for line in self.journal if line[1:4] != ("job-end", "acme", 5)]
        self.assert_problem("The job of 1 orders never ran to its end, for example [5]")

    def test_a_job_that_ran_again_needs_a_reason(self):
        self.run_job(5, "cell-a", "another", 60, 61)
        self.assert_problem("The job of 1 orders ran again without a reason, for example [5]")

    def test_two_cells_must_not_run_a_job_at_the_same_time(self):
        self.journal = [line for line in self.journal if line[6] != "another"]
        self.run_job(KILLED, "cell-a", "another", KILLED * PACE + 1, KILLED * PACE + 2)
        self.assert_problem(f"The job of order {KILLED} ran in two cells at the same time")

    def test_a_task_that_ran_twice_is_a_problem(self):
        self.journal.append((2, "daily", "beta", "-", "cell-b", "1.1.0", "schedule"))
        self.assert_problem("The daily task of beta ran 2 times")

    def test_a_broadcast_of_another_tenant_is_a_problem(self):
        self.listeners["acme"].events.append((0, {"Number": 5}))
        self.assert_problem("acme heard a broadcast of another tenant")

    def test_a_secret_in_a_log_is_a_problem(self):
        self.leaks["001-serve.log"] = ["APP_KEY"]
        self.assert_problem("The log 001-serve.log contains APP_KEY")


if __name__ == "__main__":
    unittest.main()
