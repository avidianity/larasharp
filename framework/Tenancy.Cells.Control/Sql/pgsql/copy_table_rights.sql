-- codeint-ignore-file table-read-twice -- Each part of the list reads other rows of the catalog.
select
    format('pg_class %s', oid), 'table', oid::regclass::text, '', pg_get_userbyid(relowner)::text, coalesce(relacl, acldefault('r', relowner))::text
from pg_class
where oid >= 16384 and relkind in ('r', 'p', 'v', 'm', 'f')
union all
select
    format('pg_class %s', oid), 'sequence', oid::regclass::text, '', pg_get_userbyid(relowner)::text, coalesce(relacl, acldefault('s', relowner))::text
from pg_class
where oid >= 16384 and relkind = 'S'
