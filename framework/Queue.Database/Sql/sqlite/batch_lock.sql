update job_batches set id = id where id = @id returning pending_jobs, failed_jobs, finished_at, cancelled_at;
