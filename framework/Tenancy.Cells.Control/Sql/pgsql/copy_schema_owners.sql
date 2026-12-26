select schemas.nspname::text
from pg_namespace as schemas
inner join pg_roles as owners on owners.oid = schemas.nspowner
where owners.rolname = @login
order by schemas.nspname
