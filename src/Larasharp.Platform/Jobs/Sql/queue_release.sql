-- $1 id, $2 reservation time, $3 available at
update framework.jobs
set reserved_at = null, available_at = $3
where id = $1 and reserved_at = $2;
