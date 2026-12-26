-- The lock makes a change of the status wait, so a cell that starts to drain never gets a tenant afterwards.
with target as (
    select cells.id
    from framework.cells as cells
    where cells.id = @target_cell and cells.status = 'active'
    for share
),

moved as (
    update framework.tenant_moves as moves
    set state = 'switched', switched_at = now()
    from target
    where moves.id = @id and moves.state = 'copying' and moves.target_cell_id = target.id
    returning moves.id, moves.target_cell_id, moves.target_database
)

update framework.tenants as tenants
set cell_id = moved.target_cell_id, database_name = moved.target_database, updated_at = now()
from moved
where tenants.move_id = moved.id
