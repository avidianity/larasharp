select t.id, t.code, t.name, t.time_zone, t.status, t.database_name, h.hostname
from tenant_hostnames requested
join tenants t on t.id = requested.tenant_id
-- codeint-ignore-next-line table-read-twice -- The first read finds the tenant of one hostname, and the second its first hostname.
join tenant_hostnames h on h.tenant_id = t.id
where requested.hostname = @hostname
order by h.created_at, h.hostname
limit 1;
