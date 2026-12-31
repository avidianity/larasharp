insert into framework.failed_jobs (uuid, connection, queue, payload, exception, failed_at)
values (@id, @connection, @queue, @payload::jsonb, @exception, @failed_at)
on conflict (uuid) do nothing;
