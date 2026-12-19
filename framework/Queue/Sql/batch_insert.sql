-- $1 id, $2 name, $3 total, $4 options, $5 now
insert into framework.job_batches (id, name, total_jobs, pending_jobs, failed_jobs, failed_job_ids, options, created_at)
values ($1, $2, $3, $3, 0, '[]'::jsonb, $4::jsonb, $5);
