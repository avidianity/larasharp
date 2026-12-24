select id, code, name, time_zone, status, database_name
from tenants
where code = @code;
