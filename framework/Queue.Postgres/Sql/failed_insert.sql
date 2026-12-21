-- $1 uuid, $2 connection, $3 queue, $4 payload, $5 exception, $6 failed at
insert into framework.failed_jobs (uuid, connection, queue, payload, exception, failed_at)
values ($1, $2, $3, $4::jsonb, $5, $6)
on conflict (uuid) do update
set connection = excluded.connection,
    queue = excluded.queue,
    payload = excluded.payload,
    exception = excluded.exception,
    failed_at = excluded.failed_at;
