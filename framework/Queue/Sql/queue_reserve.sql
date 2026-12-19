-- $1 id, $2 now
update framework.jobs
set reserved_at = $2, attempts = attempts + 1
where id = $1
returning id, queue, payload::text, attempts, reserved_at;
