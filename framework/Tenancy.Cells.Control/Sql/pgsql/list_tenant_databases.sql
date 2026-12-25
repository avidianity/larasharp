select tenants.database_name
from framework.tenants as tenants
left join framework.cells as cells on tenants.cell_id = cells.id
-- codeint-ignore-next-line function-on-filter-column -- There are only a few cells, and a server name has no case.
where lower(cells.database_server) is not distinct from lower(cast(@database_server as text))
order by tenants.database_name
