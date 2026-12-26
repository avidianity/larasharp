update framework.cells
set api_url = @api_url, version = @version, description = cast(@description as jsonb), updated_at = now()
where id = @id and status in ('active', 'draining')
