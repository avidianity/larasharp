select format('has no column %s', needed.name)
from unnest(cast(@columns as text [])) as needed (name)
left join pg_attribute as columns
    on columns.attrelid = cast(@table as regclass) and columns.attname = needed.name and columns.attnum > 0 and not columns.attisdropped
where columns.attname is null
