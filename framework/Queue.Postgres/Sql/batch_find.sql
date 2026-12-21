-- $1 id
select id, name, total_jobs, pending_jobs, failed_jobs, failed_job_ids::text, options::text,
       created_at, cancelled_at, finished_at
from framework.job_batches
where id = $1;
