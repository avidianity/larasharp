-- The clock of the database decides, because a client whose clock is fast would delete live locks.
delete from framework.job_atomics where expires_at <= statement_timestamp();
