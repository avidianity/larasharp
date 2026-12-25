select
    rolcanlogin,
    rolsuper,
    rolname = current_user,
    pg_has_role(oid, 'USAGE') and pg_has_role(oid, 'SET')
from pg_roles
where rolname = @login
