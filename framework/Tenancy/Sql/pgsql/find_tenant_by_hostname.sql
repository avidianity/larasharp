select t.id, t.code, t.name, t.time_zone, t.status, t.database_name
from framework.tenants t
join framework.tenant_hostnames h on h.tenant_id = t.id
where h.hostname = @hostname;
