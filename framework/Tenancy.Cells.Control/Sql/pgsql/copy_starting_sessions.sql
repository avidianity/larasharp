-- A session holds this lock from before the check of its rights until pg_stat_activity shows it.
select locks.pid, 'a starting session'
from pg_locks as locks
inner join pg_database as databases on databases.oid = locks.objid
where locks.locktype = 'object'
    and locks.classid = 'pg_database'::regclass
    and databases.datname = @name
    and locks.pid <> all(cast(@own as integer []))
