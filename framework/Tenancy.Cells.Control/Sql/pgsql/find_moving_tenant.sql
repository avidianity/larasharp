select id, code, status, database_name, cell_id, move_id is not null
from framework.tenants
where code = @code
