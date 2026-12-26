select
    entry.oid::bigint,
    space.nspname::text,
    entry.relname::text,
    pg_table_is_visible(entry.oid),
    entry.relispartition,
    field.attname::text,
    field.atttypid::bigint,
    field.attcollation::bigint
from pg_class entry
join pg_namespace space on space.oid = entry.relnamespace
join pg_attribute field on field.attrelid = entry.oid
where entry.relkind in ('r', 'p')
    and space.nspname not in ('pg_catalog', 'information_schema')
    and space.nspname !~ '^pg_(toast|temp)'
    and field.attnum > 0
    and not field.attisdropped
