select id, action, input::text, status, step, error, started_at is not null as has_started, cancel_requested_at is not null as is_cancelled
from framework.operations
where status in ('running', 'broken') and id <> @id
limit 1
