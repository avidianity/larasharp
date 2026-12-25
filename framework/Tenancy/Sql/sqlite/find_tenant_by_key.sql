select t.id, t.code, t.name, t.time_zone, t.status, t.database_name, h.hostname
from tenant_keys k
join tenants t on t.id = k.tenant_id
left join tenant_hostnames h on h.tenant_id = t.id
where k.key = @key and k.purpose = @purpose and (k.expires_at is null or k.expires_at > @now)
order by h.created_at, h.hostname;
