-- codeint-ignore-file subquery-in-select-list -- The query reads one login, so each check runs once.
-- codeint-ignore-file subquery-refers-to-outer-table -- The query reads one login, so each check runs once.
select
    logins.rolsuper,
    pg_has_role(logins.oid, 'USAGE') and pg_has_role(logins.oid, 'SET'),
    pg_has_role(logins.oid, 'MEMBER WITH ADMIN OPTION'),
    exists (select 1 from pg_database as databases where databases.datdba = logins.oid)
    or exists (select 1 from pg_tablespace as spaces where spaces.spcowner = logins.oid),
    logins.rolname = current_user
from pg_roles as logins
where logins.rolname = @login
