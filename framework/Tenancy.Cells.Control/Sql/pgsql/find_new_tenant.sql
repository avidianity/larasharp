select id, code, status, database_name, cell_id is not null
from framework.tenants
where id = @id
