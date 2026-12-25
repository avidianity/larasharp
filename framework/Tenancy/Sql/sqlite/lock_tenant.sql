-- A write transaction of SQLite already locks the database when it begins.
select 1
from tenants
where id = @id;
