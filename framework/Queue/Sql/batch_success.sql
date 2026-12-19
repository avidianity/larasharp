-- $1 id, $2 now
update framework.job_batches
set pending_jobs = pending_jobs - 1,
    finished_at = case when pending_jobs - 1 - failed_jobs = 0 then $2 else finished_at end
where id = $1
returning pending_jobs, failed_jobs;
