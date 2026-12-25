update framework.operations
set
    cancel_requested_at = now(), error = null, finished_at = null,
    status = case when status = 'failed' then 'pending' else status end
where id = @id and status <> 'done'
