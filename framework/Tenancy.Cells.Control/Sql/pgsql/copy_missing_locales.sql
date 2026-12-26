-- codeint-ignore-file function-on-filter-column -- The names come from a parameter.
-- codeint-ignore-file select-without-filter-or-limit -- The catalogs have few rows.
-- codeint-ignore-file not-in-subquery -- The subquery leaves out the names that are null.
-- The names of the operating system that this server does not know for the order or the kinds of letters.
-- The operating system ignores the case and the dash of an encoding, so UTF-8, utf-8 and UTF8 are one.
select distinct names.name
from unnest(cast(@names as text [])) as names (name)
where split_part(names.name, '.', 1) || '.' || lower(replace(split_part(names.name, '.', 2), '-', '')) not in (
    select split_part(known.name, '.', 1) || '.' || lower(replace(split_part(known.name, '.', 2), '-', ''))
    from (
        select unnest(array[collations.collcollate, collations.collctype])
        from pg_collation as collations
        where collations.collprovider = 'c'
        union all
        select unnest(array[databases.datcollate, databases.datctype])
        from pg_database as databases
    ) as known (name)
    where known.name is not null
)
