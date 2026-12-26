-- The size, and the version of the sort order that the database was made with and that the server has now.
select
    pg_database_size(databases.oid),
    databases.datcollversion,
    pg_database_collation_actual_version(databases.oid),
    current_setting('server_version_num')::integer / 10000,
    databases.datlocprovider::text,
    coalesce(databases.datlocale, databases.datcollate)
from pg_database as databases
where databases.datname = current_database()
