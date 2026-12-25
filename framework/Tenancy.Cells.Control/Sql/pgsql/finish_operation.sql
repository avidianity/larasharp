update framework.operations
set status = @status, error = @error, finished_at = now()
where id = @id and (@status in ('done', 'cancelled') or cancel_requested_at is null or @is_cancelled)
