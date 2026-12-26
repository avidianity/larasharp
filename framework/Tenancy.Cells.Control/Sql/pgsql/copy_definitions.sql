-- codeint-ignore-file subquery-refers-to-outer-table -- The catalog has few rows.
-- The functions and procedures.
-- The object, the name of the fact, the statement around the text of the fact, and the query that prints it again.
select
    format('pg_proc %s', routines.oid),
    'definition of routine ' || routines.oid::regprocedure,
    '',
    pg_get_functiondef(routines.oid),
    '',
    format('select pg_get_functiondef(%s)', routines.oid)
from pg_proc as routines
where routines.oid >= 16384 and routines.prokind <> 'a' and not exists (
    select 1
    from pg_depend as links
    where links.classid = 'pg_proc'::regclass and links.objid = routines.oid and links.deptype in ('e', 'i')
)
