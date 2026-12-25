select
    usename::text as login, coalesce(nullif(application_name, ''), 'no application name') as application,
    coalesce(host(client_addr), 'an unknown address') as address
from pg_stat_activity
where
    datname = current_database() and usename is not null and (backend_type is null or backend_type = 'client backend')
    and pid <> pg_backend_pid() and not application_name ^@ 'larasharp-control'
group by login, application, address
order by login, application, address
