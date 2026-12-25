-- The oldest hostname is the one for links, so each one is a little younger than the one before.
insert into framework.tenant_hostnames (hostname, tenant_id, created_at)
-- codeint-ignore-next-line select-without-filter-or-limit -- The rows are the hostnames that the command got.
select hostnames.hostname, @tenant_id, now() + hostnames.position * interval '1 microsecond'
from unnest(@hostnames) with ordinality as hostnames (hostname, position)
