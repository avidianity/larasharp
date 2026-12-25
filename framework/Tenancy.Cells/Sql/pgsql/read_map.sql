select routing.revision, mine.id, mine.database_name, mine.is_held
from framework.cell_routing as routing
left join (
    select tenants.id, tenants.database_name, tenants.move_id is not null as is_held
    from framework.tenants as tenants
    left join framework.tenant_moves as moves on moves.id = tenants.move_id
    where tenants.cell_id = @cell_id or moves.target_cell_id = @cell_id
) as mine on true
where routing.id
