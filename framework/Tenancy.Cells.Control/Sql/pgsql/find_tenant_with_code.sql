select
    tenants.status,
    cells.name,
    coalesce(array_agg(hostnames.hostname order by hostnames.created_at, hostnames.hostname) filter (where hostnames.hostname is not null), '{}')
from framework.tenants as tenants
left join framework.cells as cells on cells.id = tenants.cell_id
left join framework.tenant_hostnames as hostnames on hostnames.tenant_id = tenants.id
where tenants.code = @code
group by tenants.id, cells.id
