-- codeint-ignore-file function-on-filter-column -- A server has few logins, and only this function follows memberships.
-- codeint-ignore-file table-read-twice -- One read finds the login, and the other one finds the groups that give it a right.
-- The number 0 means PUBLIC. A right can belong to a group of the login. A superuser needs none, and the check of the logins reports it.
select
    quote_ident(schemas.nspname),
    coalesce(quote_ident(grantees.rolname), ''),
    rights.grantee = schemas.nspowner
from pg_namespace as schemas
cross join lateral aclexplode(coalesce(schemas.nspacl, acldefault('n', schemas.nspowner))) as rights
left join pg_roles as grantees on grantees.oid = rights.grantee
left join pg_roles as logins
    on logins.rolname = any(@logins) and not logins.rolsuper and pg_has_role(logins.oid, rights.grantee, 'USAGE')
where rights.privilege_type = 'CREATE' and schemas.nspname !~ '^pg_(toast|temp)' and (rights.grantee = 0 or logins.oid is not null)
group by schemas.nspname, schemas.nspowner, rights.grantee, grantees.rolname
order by schemas.nspname, grantees.rolname
