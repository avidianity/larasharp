update framework.operations
set
    cancel_requested_at = now(), error = null, finished_at = null,
    status = case status when 'failed' then 'pending' when 'broken' then 'running' else status end
where id = @id and status not in ('done', 'cancelled')
