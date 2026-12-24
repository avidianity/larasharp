-- codeint-ignore-next-line select-without-filter-or-limit -- Administrative commands list the hostnames of every tenant.
select tenant_id, hostname
from tenant_hostnames
order by created_at, hostname;
