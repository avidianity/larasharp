select id, action, input::text, status, step, error
from framework.operations
where status in ('pending', 'running')
order by status = 'running' desc, id
limit 1
