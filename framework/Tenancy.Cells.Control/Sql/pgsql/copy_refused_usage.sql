-- codeint-ignore-file function-on-filter-column -- The catalog has few rows, and the function gives the answer that PostgreSQL itself uses.
-- The schemas of temporary tables belong to an administrator, and a copy does not need them.
select format('the control login may not use the schema "%s", because its owner lost that right; run: grant usage on schema %I to %I;', schemas.nspname, schemas.nspname, @login)
from pg_namespace as schemas
where schemas.oid >= 16384 and schemas.nspname !~ '^pg_' and not has_schema_privilege(schemas.oid, 'usage')
