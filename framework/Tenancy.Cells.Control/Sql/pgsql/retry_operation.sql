update framework.operations
set status = 'pending', step = null, error = null, started_at = null, finished_at = null
where id = @id and status = 'failed'
