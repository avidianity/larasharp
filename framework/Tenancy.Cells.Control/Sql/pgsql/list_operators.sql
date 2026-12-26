select space.nspname::text, own.oprname::text
from pg_operator own
join pg_namespace space on space.oid = own.oprnamespace
left join pg_depend owner on owner.objid = own.oid
    and owner.classid = 'pg_operator'::regclass
    and owner.refclassid = 'pg_extension'::regclass
    and owner.deptype = 'e'
where own.oid >= 16384 and owner.objid is null
