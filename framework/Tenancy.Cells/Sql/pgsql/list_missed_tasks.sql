select missed.tenant_id, missed.task, missed.due_at
from framework.tenant_missed_tasks as missed
inner join framework.tenants as tenants on tenants.id = missed.tenant_id
inner join framework.cells as cells on cells.id = tenants.cell_id
where cells.name = @cell
