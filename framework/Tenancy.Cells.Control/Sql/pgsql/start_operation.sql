update framework.operations
set status = 'running', step = null, started_at = now()
where id = @id
