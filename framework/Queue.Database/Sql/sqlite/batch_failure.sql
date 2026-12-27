-- @job is the failed job. @cancel also cancels the batch.
update job_batches
set failed_jobs = failed_jobs + (not (exists (select 1 from json_each(failed_job_ids) where value = @job))),
    failed_job_ids = case
        when exists (select 1 from json_each(failed_job_ids) where value = @job) then failed_job_ids
        else json_insert(failed_job_ids, '$[#]', @job)
    end,
    cancelled_at = case when @cancel then coalesce(cancelled_at, @now) else cancelled_at end,
    finished_at = case
        when @cancel or pending_jobs - failed_jobs - (not (exists (select 1 from json_each(failed_job_ids) where value = @job))) = 0
        then coalesce(finished_at, @now)
        else finished_at
    end
where id = @id
returning pending_jobs, failed_jobs, finished_at, cancelled_at;
