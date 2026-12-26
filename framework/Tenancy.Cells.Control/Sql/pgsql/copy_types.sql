-- The type of a table and the type of an array follow from the table and the element.
select
    format('pg_type %s', types.oid),
    pg_get_userbyid(types.typowner)::text,
    concat_ws(
        '|', types.typtype, 'base', format_type(nullif(types.typbasetype, 0), types.typtypmod), types.typnotnull,
        'default', types.typdefault, 'collation', nullif(types.typcollation, 0)::regcollation
    )
from pg_type as types
left join pg_class as tables on tables.oid = types.typrelid
where types.oid >= 16384 and types.typinput <> 'array_in'::regproc and (tables.oid is null or tables.relkind = 'c')
