-- codeint-ignore-next-line select-without-filter-or-limit -- The check looks at every tenant.
select tenants.id, tenants.code, tenants.status, tenants.database_name, tenants.move_id is not null, cells.name
from framework.tenants as tenants
left join framework.cells as cells on cells.id = tenants.cell_id
order by tenants.code
