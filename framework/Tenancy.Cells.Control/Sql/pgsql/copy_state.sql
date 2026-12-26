-- codeint-ignore-file subquery-in-select-list -- The query reads one database, so each part runs once.
-- codeint-ignore-file subquery-refers-to-outer-table -- The query reads one database, so each part runs once.
-- codeint-ignore-file function-on-filter-column -- The query reads the rights of one database.
-- codeint-ignore-file table-read-twice -- The query needs the names of the owner, the cell and the other logins.
select
    owners.rolname,
    databases.datdba = (select selves.oid from pg_roles as selves where selves.rolname = current_user),
    databases.datallowconn,
    databases.datconnlimit,
    coalesce(shobj_description(databases.oid, 'pg_database'), ''),
    coalesce(has_database_privilege(logins.oid, databases.oid, 'CONNECT'), false),
    coalesce(has_database_privilege(logins.oid, databases.oid, 'CREATE'), false),
    coalesce(has_database_privilege(logins.oid, databases.oid, 'TEMPORARY'), false),
    (
        select coalesce(string_agg(distinct coalesce(grantees.rolname, 'PUBLIC') || repeat(' (with grant option)', rights.is_grantable::integer), ', '), '')
        from aclexplode(coalesce(databases.datacl, acldefault('d', databases.datdba))) as rights
        left join pg_roles as grantees on grantees.oid = rights.grantee
        where rights.grantee <> databases.datdba and (rights.grantee, rights.is_grantable) <> (coalesce(logins.oid, 0), false)
            and (rights.grantee <> 0 or rights.privilege_type = 'CONNECT')
    ),
    format(
        '%s|%s|%s|%s|%s|%s',
        pg_encoding_to_char(databases.encoding), databases.datlocprovider, databases.datcollate,
        databases.datctype, databases.datlocale, databases.daticurules
    )
from pg_database as databases
inner join pg_roles as owners on owners.oid = databases.datdba
left join pg_roles as logins on logins.rolname = @login
where databases.datname = @name
