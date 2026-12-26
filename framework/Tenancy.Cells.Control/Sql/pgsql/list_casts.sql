select pg_describe_object(own.tableoid, own.oid, 0)
from pg_cast own
left join pg_depend owner on owner.objid = own.oid
    and owner.classid = 'pg_cast'::regclass
    and owner.refclassid = 'pg_extension'::regclass
    and owner.deptype = 'e'
where own.oid >= 16384 and owner.objid is null
