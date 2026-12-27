update framework.job_batches set cancelled_at = coalesce(cancelled_at, @now), finished_at = coalesce(finished_at, @now) where id = @id;
