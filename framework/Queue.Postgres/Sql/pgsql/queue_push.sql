insert into framework.jobs (queue, payload, attempts, available_at, created_at)
values (@queue, @payload::jsonb, @attempts, @available_at, @now);
