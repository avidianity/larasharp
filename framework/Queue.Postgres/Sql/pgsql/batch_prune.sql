delete from framework.job_batches where finished_at < @before and pending_jobs <= failed_jobs;
