delete from framework.tenants
where id = @id and database_name = @database_name and status = 'closed' and cell_id is null
