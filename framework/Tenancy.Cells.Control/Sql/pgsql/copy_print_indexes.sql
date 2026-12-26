-- codeint-ignore-file subquery-refers-to-outer-table -- The catalog has few rows.
-- The conditions and the expressions of indexes. An exclusion constraint has the ones of its index.
-- The object, the name of the fact, the statement around the text of the fact, and the query that prints it again.
select
    format('pg_class %s', indexes.indrelid),
    format('%s of index %s', parts.name, indexes.indexrelid::regclass),
    'create view pg_temp.larasharp_print as select ',
    parts.definition,
    format(' as value from only %s', indexes.indrelid::regclass),
    'select pg_get_viewdef(''pg_temp.larasharp_print''::regclass)'
from pg_index as indexes
cross join lateral (
    select 'condition' as name, pg_get_expr(indexes.indpred, indexes.indrelid) as definition
    union all
    select 'expression ' || keys.position, pg_get_indexdef(indexes.indexrelid, keys.position, false)
    from generate_series(1, indexes.indnkeyatts::integer) as keys (position)
    where indexes.indkey[keys.position - 1] = 0
) as parts
where indexes.indexrelid >= 16384 and parts.definition is not null
