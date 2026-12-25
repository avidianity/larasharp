update framework.operations
set
    status = case status when 'broken' then 'running' else 'pending' end,
    started_at = case status when 'cancelled' then null else started_at end,
    step = null, error = null, cancel_requested_at = null, finished_at = null
where
    id = @id and status in ('failed', 'cancelled', 'broken')
    and (status <> 'broken' or cancel_requested_at is null or @may_turn_around)
