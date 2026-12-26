-- An index keeps the old name of a renamed column, but a restored one gets the new name. So the number names its columns.
-- PostgreSQL 19 keeps a counter of its own between the options.
select
    format('pg_class %s', columns.attrelid),
    'column',
    format(
        '%s.%s', columns.attrelid::regclass,
        case when classes.relkind in ('i', 'I') then columns.attnum::text else quote_ident(columns.attname) end
    ),
    jsonb_build_object(
        'position', row_number() over (partition by columns.attrelid order by columns.attnum),
        'type', format_type(columns.atttypid, columns.atttypmod),
        'required', columns.attnotnull,
        'identity', columns.attidentity,
        'generated', columns.attgenerated,
        'collation', nullif(columns.attcollation, 0)::regcollation::text,
        'storage', columns.attstorage,
        'compression', columns.attcompression,
        'statistics', nullif(columns.attstattarget, -1),
        'options', nullif(trim(regexp_replace(array_to_string(columns.attoptions, ' '), 'pg_attver=[0-9]+ ?', '')), ''),
        'own', columns.attislocal,
        'inherited', columns.attinhcount
    )::text
from pg_attribute as columns
inner join pg_class as classes on classes.oid = columns.attrelid
where columns.attnum > 0 and not columns.attisdropped and classes.oid >= 16384 and classes.relnamespace <> 'pg_toast'::regnamespace
