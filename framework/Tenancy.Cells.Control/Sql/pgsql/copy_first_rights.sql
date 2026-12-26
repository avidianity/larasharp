-- codeint-ignore-file select-without-filter-or-limit -- The comparison needs the first rights of every object of the server.
-- The rights that the server and the extensions gave to their objects. The server keeps no first rights for the schema information_schema.
select format('%s %s %s', first.classoid::regclass, first.objoid, first.objsubid), first.initprivs::text
from pg_init_privs as first
union all
select format('pg_class %s 0', views.oid), format('{%1$s=arwdDxtm/%1$s,=r/%1$s}', views.relowner::regrole)
from pg_class as views
where views.relnamespace = to_regnamespace('information_schema')
union all
select format('pg_namespace %s 0', schemas.oid), format('{%1$s=UC/%1$s,=U/%1$s}', schemas.nspowner::regrole)
from pg_namespace as schemas
where schemas.nspname = 'information_schema'
