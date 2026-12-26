-- What a dump cannot carry to another server.
select format('%s is in the tablespace "%s", which the other server does not have', tables.oid::regclass, spaces.spcname)
from pg_class as tables
inner join pg_tablespace as spaces on spaces.oid = tables.reltablespace
inner join pg_namespace as schemas on schemas.oid = tables.relnamespace
where tables.oid >= 16384 and schemas.nspname !~ '^pg_'
union all
select format('a foreign key check of %s is switched off, and a dump would switch it on', triggers.tgrelid::regclass)
from pg_trigger as triggers
where triggers.tgisinternal and triggers.tgenabled <> 'O' and triggers.tgparentid = 0
group by triggers.tgrelid
