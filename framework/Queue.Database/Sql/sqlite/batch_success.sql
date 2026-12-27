update job_batches
set pending_jobs = max(pending_jobs - 1, 0),
    failed_jobs = max(failed_jobs - (exists (select 1 from json_each(failed_job_ids) where value = @job)), 0),
    failed_job_ids = (select json_group_array(value) from json_each(failed_job_ids) where value <> @job),
    finished_at = case
        when max(pending_jobs - 1, 0) - max(failed_jobs - (exists (select 1 from json_each(failed_job_ids) where value = @job)), 0) = 0
        then coalesce(finished_at, @now)
        else finished_at
    end
where id = @id
returning pending_jobs, failed_jobs, finished_at, cancelled_at;
