-- $1 queue, $2 payload, $3 attempts, $4 available at, $5 now
insert into framework.jobs (queue, payload, attempts, available_at, created_at)
values ($1, $2::jsonb, $3, $4, $5);
