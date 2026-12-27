-- The clock of the database decides, because a client whose clock is fast would delete live locks.
delete from job_atomics where expires_at <= cast(unixepoch('subsec') * 1000 as integer);
