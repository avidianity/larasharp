select id, action, input::text, status, step, error, started_at is not null as has_started, cancel_requested_at is not null as is_cancelled
from framework.operations
where
    action = 'cell.switch'
    and (input ->> 'id', input ->> 'version', input ->> 'url', input ->> 'description')
    = (cast(@id as text), cast(@version as text), cast(@url as text), cast(@description as text))
order by id desc
limit 1
