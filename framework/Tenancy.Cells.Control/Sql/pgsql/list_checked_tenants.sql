-- codeint-ignore-file select-without-filter-or-limit -- The check looks at every tenant.
-- The id of a new tenant is the id of the operation that creates it.
select
    tenants.id,
    tenants.code,
    tenants.status,
    tenants.database_name,
    tenants.move_id is not null,
    cells.name,
    coalesce(array_agg(hostnames.hostname order by hostnames.created_at, hostnames.hostname) filter (where hostnames.hostname is not null), '{}'),
    operations.id is not null
from framework.tenants as tenants
left join framework.cells as cells on cells.id = tenants.cell_id
left join framework.operations as operations
    on operations.id = tenants.id and operations.action = 'tenant.create' and operations.status not in ('done', 'cancelled')
left join framework.tenant_hostnames as hostnames on hostnames.tenant_id = tenants.id
group by tenants.id, cells.id, operations.id
order by tenants.code
