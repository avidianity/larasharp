select t.id, t.code, t.name, t.time_zone, t.status, t.database_name, h.hostname
from framework.tenant_keys k
join framework.tenants t on t.id = k.tenant_id
left join framework.tenant_hostnames h on h.tenant_id = t.id
where k.key = @key and k.purpose = @purpose and (k.expires_at is null or k.expires_at > @now)
order by h.created_at, h.hostname;
