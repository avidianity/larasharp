select names.name
from unnest(cast(@names as text [])) as names (name)
left join pg_roles as roles on roles.rolname = names.name
where roles.oid is null
