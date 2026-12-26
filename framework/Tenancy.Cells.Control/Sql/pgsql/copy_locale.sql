-- codeint-ignore-file function-on-filter-column -- The catalog has few rows, and the function gives the answer that PostgreSQL itself uses.
-- codeint-ignore-file select-without-filter-or-limit -- The catalogs have few rows.
-- The version of a sort order on this server. No row means that the server does not know it.
-- The operating system ignores the case and the dash of an encoding, so UTF-8, utf-8 and UTF8 are one.
select coalesce(known.version, '')
from (
    select collations.collprovider, coalesce(collations.colllocale, collations.collcollate), pg_collation_actual_version(collations.oid)
    from pg_collation as collations
    union all
    select databases.datlocprovider, coalesce(databases.datlocale, databases.datcollate), pg_database_collation_actual_version(databases.oid)
    from pg_database as databases
) as known (provider, name, version)
where known.provider::text = @provider
    and split_part(known.name, '.', 1) || '.' || lower(replace(split_part(known.name, '.', 2), '-', ''))
    = split_part(@locale, '.', 1) || '.' || lower(replace(split_part(@locale, '.', 2), '-', ''))
