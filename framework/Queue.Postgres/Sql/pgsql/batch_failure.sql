-- $1 id, $2 failed job id, $3 cancel the batch, $4 now
update framework.job_batches
set failed_jobs = failed_jobs + (not (failed_job_ids @> jsonb_build_array($2::text)))::int,
    failed_job_ids = case
        when failed_job_ids @> jsonb_build_array($2::text) then failed_job_ids
        else failed_job_ids || to_jsonb($2::text)
    end,
    cancelled_at = case when $3 then coalesce(cancelled_at, $4) else cancelled_at end,
    finished_at = case
        when $3 or pending_jobs - failed_jobs - (not (failed_job_ids @> jsonb_build_array($2::text)))::int = 0
        then coalesce(finished_at, $4)
        else finished_at
    end
where id = $1
returning pending_jobs, failed_jobs, finished_at, cancelled_at;
