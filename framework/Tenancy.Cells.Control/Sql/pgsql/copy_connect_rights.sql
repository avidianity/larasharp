-- codeint-ignore-file function-on-filter-column -- The catalog has few rows.
-- The databases that give a login a right of its own.
select databases.datname::text
from pg_database as databases
where exists (
    select 1
    from aclexplode(databases.datacl) as rights
    where rights.grantee = to_regrole(quote_ident(@login))
)
