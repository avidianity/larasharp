-- codeint-ignore-file select-without-filter-or-limit -- A list of rights belongs to one database.
-- A database without a list of rights has the default ones, which let PUBLIC connect.
select
    databases.datname,
    pg_get_userbyid(databases.datdba),
    pg_get_userbyid(databases.datdba) = current_user,
    databases.datallowconn,
    array(
        select distinct case grantee when 0 then '' else pg_get_userbyid(grantee)::text end
        from aclexplode(coalesce(databases.datacl, acldefault('d', databases.datdba)))
    ),
    array(
        select pg_get_userbyid(grantee)::text
        from aclexplode(databases.datacl)
        where privilege_type = 'CONNECT' and grantee <> 0
    )
from pg_database as databases
where databases.datname = any(@names)
