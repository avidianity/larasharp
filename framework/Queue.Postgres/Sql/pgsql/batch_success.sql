update framework.job_batches
set pending_jobs = greatest(pending_jobs - 1, 0),
    failed_jobs = greatest(failed_jobs - (failed_job_ids @> jsonb_build_array(@job::text))::int, 0),
    failed_job_ids = failed_job_ids - @job::text,
    finished_at = case
        when greatest(pending_jobs - 1, 0) - greatest(failed_jobs - (failed_job_ids @> jsonb_build_array(@job::text))::int, 0) = 0
        then coalesce(finished_at, @now)
        else finished_at
    end
where id = @id
returning pending_jobs, failed_jobs, finished_at, cancelled_at;
