update framework.cells
set status = 'draining', updated_at = now()
where id = @id and status = 'active'
