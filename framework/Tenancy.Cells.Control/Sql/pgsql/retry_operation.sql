update framework.operations
set status = 'pending', step = null, error = null, cancel_requested_at = null, finished_at = null
where id = @id and status = 'failed'
