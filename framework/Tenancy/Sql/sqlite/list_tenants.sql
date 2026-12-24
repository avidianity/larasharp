-- codeint-ignore-next-line select-without-filter-or-limit -- Administrative commands list every tenant.
select t.id, t.code, t.name, t.time_zone, t.status, t.database_name, h.hostname
from tenants t
left join tenant_hostnames h on h.tenant_id = t.id
order by t.code, h.created_at, h.hostname;
