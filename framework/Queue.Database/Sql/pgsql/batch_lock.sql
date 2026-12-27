select pending_jobs, failed_jobs, finished_at, cancelled_at
from framework.job_batches
where id = @id
for update;
