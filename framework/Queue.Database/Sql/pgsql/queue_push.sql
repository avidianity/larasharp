insert into framework.jobs (queue, payload, attempts, available_at, created_at)
values (@queue, @payload::jsonb, @attempts, clock_timestamp() + @delay * interval '1 millisecond', clock_timestamp());
