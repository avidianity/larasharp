select
    format('pg_class %s', tables.oid),
    'table',
    tables.oid::regclass::text,
    format('(%I)', columns.attname),
    pg_get_userbyid(tables.relowner)::text,
    columns.attacl::text
from pg_attribute as columns
inner join pg_class as tables on tables.oid = columns.attrelid
where tables.oid >= 16384 and columns.attacl is not null and not columns.attisdropped
