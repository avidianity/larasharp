-- The clock of the database decides, because a client whose clock is fast would delete live locks.
delete from framework.job_atomics
where key in (
    select key
    -- codeint-ignore-next-line table-read-twice -- DELETE cannot skip locked rows, so the subquery locks only available keys.
    from framework.job_atomics
    where expires_at <= statement_timestamp()
    for update skip locked
);
