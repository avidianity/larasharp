-- codeint-ignore-file subquery-refers-to-outer-table -- The catalog has few rows.
-- The queries of the views.
-- The object, the name of the fact, the statement around the text of the fact, and the query that prints it again.
select
    format('pg_class %s', views.oid),
    'query of view ' || views.oid::regclass,
    'create view pg_temp.larasharp_print as ',
    pg_get_viewdef(views.oid),
    '',
    'select pg_get_viewdef(''pg_temp.larasharp_print''::regclass)'
from pg_class as views
where views.oid >= 16384 and views.relkind in ('v', 'm') and not exists (
    select 1
    from pg_depend as links
    where links.classid = 'pg_class'::regclass and links.objid = views.oid and links.deptype = 'e'
)
