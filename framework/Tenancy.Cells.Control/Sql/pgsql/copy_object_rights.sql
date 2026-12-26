select format('pg_proc %s', oid), 'routine', oid::regprocedure::text, '', pg_get_userbyid(proowner)::text, coalesce(proacl, acldefault('f', proowner))::text
from pg_proc
where oid >= 16384
union all
select format('pg_namespace %s', oid), 'schema', format('%I', nspname), '', pg_get_userbyid(nspowner)::text, coalesce(nspacl, acldefault('n', nspowner))::text
from pg_namespace
where nspname = 'public' or (oid >= 16384 and nspname !~ '^pg_')
union all
select format('pg_language %s', oid), 'language', format('%I', lanname), '', pg_get_userbyid(lanowner)::text, coalesce(lanacl, acldefault('l', lanowner))::text
from pg_language
where oid >= 16384
union all
select format('pg_largeobject %s', oid), 'large object', oid::text, '', pg_get_userbyid(lomowner)::text, coalesce(lomacl, acldefault('L', lomowner))::text
from pg_largeobject_metadata
where oid > 0
