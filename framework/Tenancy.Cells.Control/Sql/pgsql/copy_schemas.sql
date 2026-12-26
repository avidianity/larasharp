select format('pg_namespace %s', oid), pg_get_userbyid(nspowner)::text, ''
from pg_namespace
where nspname = 'public' or (oid >= 16384 and nspname !~ '^pg_')
union all
select format('pg_language %s', oid), pg_get_userbyid(lanowner)::text, ''
from pg_language
where oid >= 16384
union all
select format('pg_largeobject %s', oid), pg_get_userbyid(lomowner)::text, ''
from pg_largeobject_metadata
where oid > 0
