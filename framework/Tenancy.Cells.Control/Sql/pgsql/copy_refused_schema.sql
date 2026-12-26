-- codeint-ignore-file function-on-filter-column -- The catalog has few rows, and the function gives the answer that PostgreSQL itself uses.
-- A dump does not say when the schema public differs from the one in a new database.
select 'the schema public is missing, or it has another owner or comment than in a new database'
where not exists (
    select 1
    from pg_namespace as schemas
    inner join pg_roles as owners on owners.oid = schemas.nspowner
    where schemas.nspname = 'public' and (
        owners.rolname = @login
        or (owners.rolname = 'pg_database_owner' and obj_description(schemas.oid, 'pg_namespace') is not distinct from 'standard public schema')
    )
)
