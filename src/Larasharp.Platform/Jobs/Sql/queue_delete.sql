-- $1 id, $2 reservation time
delete from framework.jobs where id = $1 and reserved_at = $2;
