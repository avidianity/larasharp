-- codeint-ignore-file table-read-twice -- Each part of the list reads other rows of the catalog.
-- What a crash of the server left in the schemas for temporary objects. The files of such a table can be gone, and a dump leaves all of it out.
select format('pg_class %s', classes.oid)
from pg_class as classes
inner join pg_namespace as schemas on schemas.oid = classes.relnamespace
where schemas.nspname like 'pg\_temp\_%'
union all
select format('pg_type %s', types.oid)
from pg_type as types
inner join pg_namespace as schemas on schemas.oid = types.typnamespace
where schemas.nspname like 'pg\_temp\_%'
union all
select format('pg_constraint %s', constraints.oid)
from pg_constraint as constraints
inner join pg_namespace as schemas on schemas.oid = constraints.connamespace
where schemas.nspname like 'pg\_temp\_%'
union all
select format('%s %s', links.classid::regclass, links.objid)
from pg_depend as links
inner join pg_namespace as schemas on schemas.oid = links.refobjid
where links.refclassid = 'pg_namespace'::regclass and schemas.nspname like 'pg\_temp\_%'
