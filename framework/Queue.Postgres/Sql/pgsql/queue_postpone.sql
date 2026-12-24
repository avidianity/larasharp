-- $1 id, $2 reservation time, $3 available at
-- The reservation counted an attempt that never ran, so this takes it back.
update framework.jobs
set reserved_at = null, available_at = $3, attempts = attempts - 1
where id = $1 and reserved_at = $2;
