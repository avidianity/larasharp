update framework.tenants
set status = 'closed', cell_id = null, updated_at = now()
where id = @id and database_name = @database_name and status = 'provisioning' and move_id is null
