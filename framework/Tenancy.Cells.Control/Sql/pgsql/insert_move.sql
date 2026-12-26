insert into framework.tenant_moves
(
    id, tenant_id, source_cell_id, target_cell_id, operation_id, source_database, target_database, source_server, target_server,
    state, is_back, requested_by
)
select
    @id, tenants.id, @source_cell, @target_cell, operations.id, tenants.database_name, @target_database, @source_server, @target_server,
    'closing', @is_back, operations.requested_by
from framework.tenants as tenants
inner join framework.operations as operations on operations.id = @operation
where tenants.id = @tenant and tenants.cell_id = @source_cell and tenants.database_name = @source_database
    and tenants.move_id is null and tenants.status <> 'provisioning'
