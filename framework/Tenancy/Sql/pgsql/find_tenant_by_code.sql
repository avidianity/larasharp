select t.id, t.code, t.name, t.time_zone, t.status, t.database_name, h.hostname
from framework.tenants t
left join framework.tenant_hostnames h on h.tenant_id = t.id
where t.code = @code
order by h.created_at, h.hostname
limit 1;
