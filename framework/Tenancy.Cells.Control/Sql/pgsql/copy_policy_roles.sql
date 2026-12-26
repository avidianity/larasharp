select
    format('pg_class %s', policies.polrelid),
    'role of policy',
    format('%I on %s', policies.polname, policies.polrelid::regclass) || ': ' || roles.rolname,
    roles.rolname::text
from pg_policy as policies
inner join pg_roles as roles on roles.oid = any(policies.polroles)
where policies.oid >= 16384
