select id, name, total_jobs, pending_jobs, failed_jobs, failed_job_ids, options,
       created_at, cancelled_at, finished_at
from job_batches
where id = @id;
