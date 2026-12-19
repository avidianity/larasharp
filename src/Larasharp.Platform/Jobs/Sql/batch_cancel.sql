-- $1 id, $2 now
update framework.job_batches set cancelled_at = coalesce(cancelled_at, $2), finished_at = coalesce(finished_at, $2) where id = $1;
