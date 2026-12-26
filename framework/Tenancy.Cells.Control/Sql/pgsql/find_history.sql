-- Without the table there is no row. False means that reading it could run a function of the cell, as for the mark of the tenant.
select
    (classes.relkind, classes.relhasrules, classes.relrowsecurity, classes.relforcerowsecurity) = ('r', false, false, false)
    and count(distinct columns.attname) filter (where columns.atttypid = 'pg_catalog.text'::regtype and columns.attgenerated = '') = 2
    and count(indexes.indexprs) + count(indexes.indpred) + count(statistics.stxexprs) = 0
from pg_class as classes
inner join pg_namespace as schemas on schemas.oid = classes.relnamespace
left join pg_attribute as columns on columns.attrelid = classes.oid and columns.attname in ('name', 'checksum')
left join pg_index as indexes on indexes.indrelid = classes.oid
left join pg_statistic_ext as statistics on statistics.stxrelid = classes.oid
where schemas.nspname = 'public' and classes.relname = 'migrations'
group by classes.relkind, classes.relhasrules, classes.relrowsecurity, classes.relforcerowsecurity
