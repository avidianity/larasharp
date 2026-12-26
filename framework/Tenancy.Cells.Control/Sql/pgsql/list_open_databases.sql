select
    datname::text,
    case when not has_database_privilege(oid, 'CONNECT') then format('grant connect on database %I to %I', datname, current_user) end
from pg_database
where datname = any(@names) and datallowconn and datconnlimit <> -2
order by datname
