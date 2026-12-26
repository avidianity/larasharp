-- codeint-ignore-file function-on-filter-column -- A server has few logins, and only this function follows memberships.
-- codeint-ignore-file table-read-twice -- One read finds the login, and the other one finds the groups that give it a right.
-- A member can use the attributes of its groups with SET ROLE. The two groups of PostgreSQL can run programs and change files on the server. The groups of a login include the login.
select
    logins.rolcanlogin,
    bool_or(roles.rolsuper or roles.rolcreatedb or roles.rolcreaterole or roles.rolreplication or roles.rolname in ('pg_execute_server_program', 'pg_write_server_files')),
    logins.rolname = current_user,
    pg_has_role(logins.oid, 'USAGE') and pg_has_role(logins.oid, 'SET')
from pg_roles as logins
inner join pg_roles as roles on pg_has_role(logins.oid, roles.oid, 'MEMBER')
where logins.rolname = @login
group by logins.oid, logins.rolname, logins.rolcanlogin
