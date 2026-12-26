-- The type of a table and the type of an array have the rights of the table and the element.
select
    format('pg_type %s', types.oid),
    'type',
    types.oid::regtype::text,
    '',
    pg_get_userbyid(types.typowner)::text,
    coalesce(types.typacl, acldefault('T', types.typowner))::text
from pg_type as types
left join pg_class as tables on tables.oid = types.typrelid
where types.oid >= 16384 and types.typtype in ('e', 'd', 'r', 'c') and (tables.oid is null or tables.relkind = 'c')
