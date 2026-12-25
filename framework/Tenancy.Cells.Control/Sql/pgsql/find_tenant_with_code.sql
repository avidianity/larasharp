select tenants.status, cells.name
from framework.tenants as tenants
left join framework.cells as cells on cells.id = tenants.cell_id
where tenants.code = @code
