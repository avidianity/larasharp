-- The lock makes a change of the status wait, so a cell that starts to drain never gets this tenant afterwards.
with cell as (
    select id
    from framework.cells
    where id = @cell_id and status = 'active'
    for share
)
insert into framework.tenants (id, code, name, time_zone, status, database_name, cell_id, created_at, updated_at)
-- codeint-ignore-next-line select-without-filter-or-limit -- The locked cell is at most one row.
select @id, @code, @name, @time_zone, 'provisioning', @database_name, cell.id, now(), now()
from cell
