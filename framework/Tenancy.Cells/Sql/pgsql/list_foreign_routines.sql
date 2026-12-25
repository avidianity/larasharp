select format(
    'alter routine %I.%I(%s) owner to %I',
    schemas.nspname,
    routines.proname,
    -- The arguments of an aggregate can contain ORDER BY, which only ALTER AGGREGATE accepts. The types alone work for every aggregate.
    case routines.prokind
        when 'a' then oidvectortypes(routines.proargtypes)
        else pg_get_function_identity_arguments(routines.oid)
    end,
    current_user
)
from pg_proc as routines
inner join pg_namespace as schemas on schemas.oid = routines.pronamespace
-- An extension owns its functions, and a range type owns the ones that build its values.
left join pg_depend as links
    on links.classid = 'pg_proc'::regclass and links.objid = routines.oid and links.deptype in ('e', 'i')
where schemas.nspname !~ '^(pg_|information_schema$)'
    and links.objid is null
    -- codeint-ignore-next-line function-on-filter-column -- The catalog of one tenant is small, and only this function follows memberships.
    and not pg_has_role(routines.proowner, 'USAGE')
order by schemas.nspname, routines.proname
