select tenants.id, tenants.code, tenants.status, tenants.database_name, true
from framework.operations as operations
inner join framework.tenants as tenants on tenants.id = operations.id
inner join framework.cells as cells on cells.id = tenants.cell_id
where
    operations.action = 'tenant.create' and operations.status = 'done' and operations.input = cast(@input as jsonb)
    and cells.name = @cell and tenants.status in ('provisioning', 'active', 'paused')
