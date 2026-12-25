select id, action, input::text, status, step, error
from framework.operations
where action = @action and input = cast(@input as jsonb)
order by id desc
limit 1
