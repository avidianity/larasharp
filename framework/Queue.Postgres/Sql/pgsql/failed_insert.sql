insert into framework.failed_jobs (uuid, connection, queue, payload, exception, failed_at)
values (@id, @connection, @queue, @payload::jsonb, @exception, @failed_at)
on conflict (uuid) do update
set connection = excluded.connection,
    queue = excluded.queue,
    payload = excluded.payload,
    exception = excluded.exception,
    failed_at = excluded.failed_at;
