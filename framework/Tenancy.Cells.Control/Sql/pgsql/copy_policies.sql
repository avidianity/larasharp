-- The list of the expressions has the condition and the check.
select
    format('pg_class %s', policies.polrelid),
    'policy',
    format('%I on %s', policies.polname, policies.polrelid::regclass),
    concat_ws(' ', policies.polcmd, policies.polpermissive)
from pg_policy as policies
where policies.oid >= 16384
