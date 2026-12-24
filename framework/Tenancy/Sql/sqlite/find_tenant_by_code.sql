select t.id, t.code, t.name, t.time_zone, t.status, t.database_name, h.hostname
from tenants t
left join tenant_hostnames h on h.tenant_id = t.id
where t.code = @code
order by h.created_at, h.hostname
limit 1;
