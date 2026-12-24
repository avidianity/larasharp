select id, code, name, time_zone, status, database_name
from framework.tenants
where code = @code;
