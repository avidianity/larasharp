select moves.tenant_id, moves.target_database, moves.state, cells.name
from framework.tenant_moves as moves
inner join framework.cells as cells on cells.id = moves.target_cell_id
where moves.id = @id
