select format('alter type %I.%I owner to %I', schemas.nspname, types.typname, current_user)
from pg_type as types
inner join pg_namespace as schemas on schemas.oid = types.typnamespace
-- An extension owns its types, and the server makes the types of tables, arrays and multiranges itself.
left join pg_depend as links
    on links.classid = 'pg_type'::regclass and links.objid = types.oid and links.deptype in ('e', 'i')
where schemas.nspname !~ '^(pg_|information_schema$)'
    and links.objid is null
    -- codeint-ignore-next-line function-on-filter-column -- The catalog of one tenant is small, and only this function follows memberships.
    and not pg_has_role(types.typowner, 'USAGE')
order by schemas.nspname, types.typname
