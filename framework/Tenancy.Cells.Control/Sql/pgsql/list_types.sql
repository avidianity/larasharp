select
    type.oid::bigint,
    space.nspname::text,
    type.typname::text,
    pg_type_is_visible(type.oid),
    type.typcollation::bigint,
    type.typbasetype::bigint,
    type.typarray::bigint,
    type.typtype::text,
    type.oid >= 16384,
    owner.objid is not null
from pg_type type
join pg_namespace space on space.oid = type.typnamespace
left join pg_depend owner on owner.objid = type.oid
    and owner.classid = 'pg_type'::regclass
    and owner.refclassid = 'pg_extension'::regclass
    and owner.deptype = 'e'
where type.typisdefined
