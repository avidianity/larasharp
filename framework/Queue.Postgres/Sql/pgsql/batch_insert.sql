insert into framework.job_batches (id, name, total_jobs, pending_jobs, failed_jobs, failed_job_ids, options, created_at)
values (@id, @name, @total, @total, 0, '[]'::jsonb, @options::jsonb, @now);
