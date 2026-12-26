select
    space.nspname::text,
    own.opcname::text,
    pg_opclass_is_visible(own.oid),
    own.opcdefault,
    owner.objid is not null
from pg_opclass own
join pg_namespace space on space.oid = own.opcnamespace
left join pg_depend owner on owner.objid = own.oid
    and owner.classid = 'pg_opclass'::regclass
    and owner.refclassid = 'pg_extension'::regclass
    and owner.deptype = 'e'
where own.oid >= 16384
