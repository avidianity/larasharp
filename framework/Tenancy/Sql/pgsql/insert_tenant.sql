insert into framework.tenants (id, code, name, time_zone, status, database_name, created_at, updated_at)
values (@id, @code, @name, @time_zone, @status, @database_name, @now, @now);
