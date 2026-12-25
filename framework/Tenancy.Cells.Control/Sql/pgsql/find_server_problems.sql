select 'The control tool needs PostgreSQL 17 or later.' as problem
where current_setting('server_version_num')::integer < 170000
union all
select format('The control login %I may not create logins. Run as an administrator: alter role %I createrole', rolname, rolname)
from pg_roles
where rolname = current_user and not (rolcreaterole or rolsuper)
union all
select format('Every login has rights on database %I, and it belongs to %I. Run with that login: revoke all on database %I from public', datname, pg_get_userbyid(datdba), datname)
from pg_database
where
    datname = any(@databases)
    -- codeint-ignore-next-line function-on-filter-column -- The catalog has few of these rows, and only this function follows memberships.
    and has_database_privilege('public', oid, 'connect, temporary') and not pg_has_role(datdba, 'usage')
