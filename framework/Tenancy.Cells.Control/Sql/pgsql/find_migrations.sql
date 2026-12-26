-- Without a table of applied migrations there is no row. False means that reading it could run a function of the cell, as for the mark in find_mark.sql.
select
    (classes.relkind, classes.relhasrules, classes.relrowsecurity, classes.relforcerowsecurity) = ('r', false, false, false)
    and count(distinct expected.name) = 3
    and count(indexes.indexprs) + count(indexes.indpred) + count(statistics.stxexprs) = 0,
    pg_get_userbyid(classes.relowner)::text
from pg_class as classes
inner join pg_namespace as schemas on schemas.oid = classes.relnamespace
left join pg_attribute as columns on columns.attrelid = classes.oid
left join (
    values ('name', 'pg_catalog.text'::regtype), ('checksum', 'pg_catalog.text'::regtype), ('batch', 'pg_catalog.int4'::regtype)
) as expected (name, type) on (expected.name, expected.type, '') = (columns.attname, columns.atttypid, columns.attgenerated)
left join pg_index as indexes on indexes.indrelid = classes.oid
left join pg_statistic_ext as statistics on statistics.stxrelid = classes.oid
where schemas.nspname = 'public' and classes.relname = 'migrations'
group by classes.relkind, classes.relhasrules, classes.relrowsecurity, classes.relforcerowsecurity, classes.relowner
