select operations.input::text
from framework.tenant_moves as moves
inner join framework.operations as operations on operations.id = moves.operation_id
where moves.id = @move
