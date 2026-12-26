-- codeint-ignore-file function-on-filter-column -- The catalog has few rows, and the function gives the answer that PostgreSQL itself uses.
-- codeint-ignore-file select-without-filter-or-limit -- The catalogs have few rows.
-- The version of a sort order on this server. No row means that the server does not know it.
-- The operating system ignores the case and the dash of an encoding, so UTF-8, utf-8 and UTF8 are one.
-- The function for the version of a database fails when somebody drops this database at the same moment, so only template0 gets it.
-- Another database gives the version that it stored, and this one only counts for a sort order that nothing else has.
select coalesce(known.version, '')
from (
    select 1, collations.collprovider, coalesce(collations.colllocale, collations.collcollate), pg_collation_actual_version(collations.oid)
    from pg_collation as collations
    union all
    select
        case when databases.datname = 'template0' then 1 else 2 end,
        databases.datlocprovider,
        coalesce(databases.datlocale, databases.datcollate),
        case when databases.datname = 'template0' then pg_database_collation_actual_version(databases.oid) else databases.datcollversion end
    from pg_database as databases
) as known (place, provider, name, version)
where known.provider::text = @provider
    and split_part(known.name, '.', 1) || '.' || lower(replace(split_part(known.name, '.', 2), '-', ''))
    = split_part(@locale, '.', 1) || '.' || lower(replace(split_part(@locale, '.', 2), '-', ''))
order by known.place
fetch first 1 row with ties
