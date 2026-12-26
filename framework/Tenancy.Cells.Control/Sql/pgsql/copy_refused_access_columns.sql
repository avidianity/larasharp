-- A column of another type or with a default can run code of the tenant.
select format('has the column %I with a default or with another type', columns.attname)
from pg_attribute as columns
where columns.attrelid = cast(@table as regclass) and columns.attnum > 0 and not columns.attisdropped
    and (columns.atthasdef or columns.atttypid not in ('text'::regtype, 'timestamptz'::regtype, 'boolean'::regtype))
