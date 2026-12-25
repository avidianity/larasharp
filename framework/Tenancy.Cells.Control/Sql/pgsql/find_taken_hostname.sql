select hostnames.hostname, tenants.code
from framework.tenant_hostnames as hostnames
inner join framework.tenants as tenants on tenants.id = hostnames.tenant_id
where hostnames.hostname = any(@hostnames)
order by hostnames.hostname
limit 1
