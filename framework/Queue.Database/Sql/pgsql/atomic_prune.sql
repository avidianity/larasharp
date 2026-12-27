-- Lock the rows before using their physical addresses within this statement.
delete from framework.job_atomics
where ctid = any(array(
    select ctid
    -- codeint-ignore-next-line table-read-twice -- DELETE cannot skip locked rows or limit the batch.
    from framework.job_atomics
    where expires_at <= statement_timestamp()
    order by expires_at
    limit 5000
    for update skip locked
));
