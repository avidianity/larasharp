select format('%I.%I', schemas.nspname, classes.relname)
from pg_class as classes
inner join pg_namespace as schemas on schemas.oid = classes.relnamespace
left join pg_depend as links
    on links.classid = 'pg_class'::regclass and links.objid = classes.oid and links.deptype = 'e'
where classes.relkind in ('r', 'p', 'v', 'm', 'S', 'f')
    and schemas.nspname !~ '^(pg_|information_schema$)'
    and links.objid is null
    -- codeint-ignore-next-line function-on-filter-column -- The catalog of one tenant is small, and only this function follows memberships.
    and not pg_has_role(classes.relowner, 'USAGE')
order by schemas.nspname, classes.relname
limit 5
