delete from job_batches where finished_at < @before and pending_jobs <= failed_jobs;
