-- $1 id, $2 job id, $3 now
update framework.job_batches
set pending_jobs = greatest(pending_jobs - 1, 0),
    failed_jobs = greatest(failed_jobs - (failed_job_ids @> jsonb_build_array($2::text))::int, 0),
    failed_job_ids = failed_job_ids - $2::text,
    finished_at = case
        when greatest(pending_jobs - 1, 0) - greatest(failed_jobs - (failed_job_ids @> jsonb_build_array($2::text))::int, 0) = 0
        then coalesce(finished_at, $3)
        else finished_at
    end
where id = $1
returning pending_jobs, failed_jobs, finished_at, cancelled_at;
