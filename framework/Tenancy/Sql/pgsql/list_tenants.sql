-- codeint-ignore-next-line select-without-filter-or-limit -- Administrative commands list every tenant.
select id, code, name, time_zone, status, database_name
from framework.tenants
order by code;
