-- Without a mark there is no row. False means that reading it could run a function of the cell, also while PostgreSQL only plans the query.
-- A mark that is safe is an ordinary table without rules and policies, with a normal UUID, and without expressions in indexes and statistics.
select
    coalesce(
        (classes.relkind, classes.relhasrules, classes.relrowsecurity, classes.relforcerowsecurity, columns.atttypid, columns.attgenerated)
        = ('r', false, false, false, 'pg_catalog.uuid'::regtype, ''),
        false
    ) and count(indexes.indexprs) + count(indexes.indpred) + count(statistics.stxexprs) = 0
from pg_class as classes
inner join pg_namespace as schemas on schemas.oid = classes.relnamespace
left join pg_attribute as columns on columns.attrelid = classes.oid and columns.attname = 'tenant_id'
left join pg_index as indexes on indexes.indrelid = classes.oid
left join pg_statistic_ext as statistics on statistics.stxrelid = classes.oid
where schemas.nspname = 'framework' and classes.relname = 'tenant_owner'
group by
    classes.relkind, classes.relhasrules, classes.relrowsecurity, classes.relforcerowsecurity, columns.atttypid, columns.attgenerated
