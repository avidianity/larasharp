update framework.cells
set
    api_url = @api_url, version = @version, database_login = @database_login, description = cast(@description as jsonb),
    status = 'active', updated_at = now()
where id = @id and status = 'creating'
