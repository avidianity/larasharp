-- codeint-ignore-file function-on-filter-column -- A server has few logins, and only this function follows memberships.
-- The rights follow memberships, so they also name a login that has a right through a group.
-- They are null when somebody drops the database at the same moment, and then it is not there any more.
select
    databases.datname,
    pg_get_userbyid(databases.datdba),
    pg_get_userbyid(databases.datdba) = current_user,
    databases.datallowconn,
    databases.datconnlimit = -2,
    coalesce(has_database_privilege('public', databases.oid, 'CONNECT, CREATE, TEMPORARY'), false),
    coalesce(array_agg(logins.rolname::text) filter (where has_database_privilege(logins.oid, databases.oid, 'CONNECT')), '{}'),
    coalesce(array_agg(logins.rolname::text) filter (where has_database_privilege(logins.oid, databases.oid, 'CREATE')), '{}'),
    coalesce(array_agg(logins.rolname::text) filter (where has_database_privilege(logins.oid, databases.oid, 'CONNECT, CREATE, TEMPORARY')), '{}')
from pg_database as databases
left join pg_roles as logins on logins.rolname = any(@logins)
where databases.datname = any(@names) and has_database_privilege('public', databases.oid, 'CONNECT') is not null
group by databases.oid, databases.datname, databases.datdba, databases.datallowconn, databases.datconnlimit
