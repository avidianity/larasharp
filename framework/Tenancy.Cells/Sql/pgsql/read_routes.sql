-- One statement reads everything, so all rows belong to the same revision.
select 'revision' as kind, routing.revision as id, null::uuid as cell_id, '' as name, false as flag, 0::bigint as place
from framework.cell_routing as routing
where routing.id
union all
-- An active cell of the newest version line takes the requests that name no tenant.
select
    'cell', cells.id, null, cells.api_url, cells.status = 'active',
    row_number() over (order by string_to_array(cells.version_line, '.')::numeric [] desc, cells.name)
from framework.cells as cells
where cells.api_url is not null and cells.status <> 'retired'
union all
-- codeint-ignore-next-line select-without-filter-or-limit -- The router keeps every tenant in memory.
select 'tenant', tenants.id, tenants.cell_id, tenants.code, tenants.status = 'closed', 0
from framework.tenants as tenants
union all
-- codeint-ignore-next-line select-without-filter-or-limit -- The router keeps every hostname in memory.
select 'hostname', hostnames.tenant_id, null, hostnames.hostname, false, 0
from framework.tenant_hostnames as hostnames
union all
select 'key', keys.tenant_id, null, keys.key, false, 0
from framework.tenant_keys as keys
where keys.expires_at is null or keys.expires_at > now()
