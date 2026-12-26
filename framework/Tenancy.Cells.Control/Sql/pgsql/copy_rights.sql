-- The rights that differ from the ones of a new object: the object, its part, its number, its description and the rights.
select format('pg_class %s', oid), 0, oid::bigint, pg_describe_object('pg_class'::regclass, oid, 0), relacl::text
from pg_class
where relacl is not null
union all
select format('pg_class %s', attrelid), attnum, attrelid::bigint, pg_describe_object('pg_class'::regclass, attrelid, attnum), attacl::text
from pg_attribute
where attacl is not null
union all
select format('pg_proc %s', oid), 0, oid::bigint, pg_describe_object('pg_proc'::regclass, oid, 0), proacl::text
from pg_proc
where proacl is not null
union all
select format('pg_type %s', oid), 0, oid::bigint, pg_describe_object('pg_type'::regclass, oid, 0), typacl::text
from pg_type
where typacl is not null
union all
select format('pg_namespace %s', oid), 0, oid::bigint, pg_describe_object('pg_namespace'::regclass, oid, 0), nspacl::text
from pg_namespace
where nspacl is not null and nspname not in ('public', 'pg_toast')
union all
select format('pg_language %s', oid), 0, oid::bigint, pg_describe_object('pg_language'::regclass, oid, 0), lanacl::text
from pg_language
where lanacl is not null
