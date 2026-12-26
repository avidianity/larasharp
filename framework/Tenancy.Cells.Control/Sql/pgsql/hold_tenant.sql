update framework.tenants
set move_id = @move, updated_at = now()
where id = @tenant and move_id is null
