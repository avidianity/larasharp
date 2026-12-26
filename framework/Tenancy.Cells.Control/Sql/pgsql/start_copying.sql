update framework.tenant_moves
set state = 'copying', closed_at = now()
where id = @id and state = 'closing'
