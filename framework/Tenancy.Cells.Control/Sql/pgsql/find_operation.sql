select id, action, input::text, status, step, error
from framework.operations
where id = @id
