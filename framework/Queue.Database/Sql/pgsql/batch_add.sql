update framework.job_batches
set total_jobs = total_jobs + @jobs,
    pending_jobs = pending_jobs + @jobs
where id = @id
  and cancelled_at is null
  and finished_at is null
returning id, name, total_jobs, pending_jobs, failed_jobs, failed_job_ids::text, options::text,
          created_at, cancelled_at, finished_at;
