insert into framework.cells (id, name, version_line, database_server, status)
values (@id, @name, @version_line, @database_server, 'creating')
on conflict do nothing
