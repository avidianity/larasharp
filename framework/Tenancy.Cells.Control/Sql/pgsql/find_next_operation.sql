select id, action, input::text, status, step, error, started_at is not null as has_started, cancel_requested_at is not null as is_cancelled
from framework.operations
where status in ('pending', 'running', 'broken')
order by status <> 'pending' desc, id
limit 1
