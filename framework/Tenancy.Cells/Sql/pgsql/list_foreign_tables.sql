select format('alter table %I.%I owner to %I', schemas.nspname, classes.relname, current_user)
from pg_class as classes
inner join pg_namespace as schemas on schemas.oid = classes.relnamespace
-- An extension owns its tables, and a sequence of a column always has the owner of its table.
left join pg_depend as links
    on links.classid = 'pg_class'::regclass and links.objid = classes.oid
    and (links.deptype = 'e' or (classes.relkind = 'S' and links.deptype in ('a', 'i')))
where classes.relkind in ('r', 'p', 'v', 'm', 'S', 'f')
    and schemas.nspname !~ '^(pg_|information_schema$)'
    and links.objid is null
    -- codeint-ignore-next-line function-on-filter-column -- The catalog of one tenant is small, and only this function follows memberships.
    and not pg_has_role(classes.relowner, 'USAGE')
order by schemas.nspname, classes.relname
