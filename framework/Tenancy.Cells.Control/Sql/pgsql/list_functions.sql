select space.nspname::text, own.proname::text
from pg_proc own
join pg_namespace space on space.oid = own.pronamespace
where own.oid >= 16384
