-- codeint-ignore-file tables-without-join-condition -- The function counts the columns of one index.
-- The name in the table, the order, the operators and the sort order. The list of the expressions has the text of an expression.
select
    format('pg_class %s', indexes.indrelid),
    'column',
    format('%s of index %s', keys.position + 1, indexes.indexrelid::regclass),
    concat_ws(
        ' ', coalesce(quote_ident(columns.attname), 'an expression'), indexes.indoption[keys.position],
        classes.opcnamespace::regnamespace, quote_ident(classes.opcname), nullif(indexes.indcollation[keys.position], 0)::regcollation
    )
from pg_index as indexes
inner join pg_class as tables on tables.oid = indexes.indrelid and tables.relkind <> 't'
cross join generate_series(0, indexes.indnatts - 1) as keys (position)
left join pg_attribute as columns on columns.attrelid = indexes.indrelid and columns.attnum = indexes.indkey[keys.position]
left join pg_opclass as classes on classes.oid = indexes.indclass[keys.position]
where indexes.indexrelid >= 16384
