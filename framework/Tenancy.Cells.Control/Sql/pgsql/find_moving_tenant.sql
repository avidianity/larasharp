-- After the switch of a move that is not finished, the cell is still the one that the tenant left. So a repeated command has the same input.
select tenants.id, tenants.code, tenants.status, tenants.database_name, coalesce(moves.source_cell_id, tenants.cell_id)
from framework.tenants as tenants
left join framework.tenant_moves as moves on moves.id = tenants.move_id
where tenants.code = @code
