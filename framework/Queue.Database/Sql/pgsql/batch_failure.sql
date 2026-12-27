-- @job is the failed job. @cancel also cancels the batch.
update framework.job_batches
set failed_jobs = failed_jobs + (not (failed_job_ids @> jsonb_build_array(@job::text)))::int,
    failed_job_ids = case
        when failed_job_ids @> jsonb_build_array(@job::text) then failed_job_ids
        else failed_job_ids || to_jsonb(@job::text)
    end,
    cancelled_at = case when @cancel then coalesce(cancelled_at, @now) else cancelled_at end,
    finished_at = case
        when @cancel or pending_jobs - failed_jobs - (not (failed_job_ids @> jsonb_build_array(@job::text)))::int = 0
        then coalesce(finished_at, @now)
        else finished_at
    end
where id = @id
returning pending_jobs, failed_jobs, finished_at, cancelled_at;
