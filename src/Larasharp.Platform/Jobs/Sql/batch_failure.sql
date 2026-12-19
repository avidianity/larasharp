-- $1 id, $2 failed job id, $3 cancel the batch, $4 now
update framework.job_batches
set failed_jobs = failed_jobs + 1,
    failed_job_ids = failed_job_ids || to_jsonb($2::text),
    cancelled_at = case when $3 then coalesce(cancelled_at, $4) else cancelled_at end,
    finished_at = case when pending_jobs - failed_jobs - 1 = 0 then $4 else finished_at end
where id = $1
returning pending_jobs, failed_jobs;
