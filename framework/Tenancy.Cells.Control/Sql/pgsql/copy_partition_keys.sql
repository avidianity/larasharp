-- codeint-ignore-file tables-without-join-condition -- The function counts the columns of one key.
-- The kind of the partitions, and the name, the operators and the sort order of each column. The list of the expressions has their text.
select
    format('pg_class %s', tables.partrelid),
    'column',
    format('%s of the partition key of %s', keys.position + 1, tables.partrelid::regclass),
    concat_ws(
        ' ', tables.partstrat, coalesce(quote_ident(columns.attname), 'an expression'),
        classes.opcnamespace::regnamespace, quote_ident(classes.opcname), nullif(tables.partcollation[keys.position], 0)::regcollation
    )
from pg_partitioned_table as tables
cross join generate_series(0, tables.partnatts - 1) as keys (position)
left join pg_attribute as columns on columns.attrelid = tables.partrelid and columns.attnum = tables.partattrs[keys.position]
left join pg_opclass as classes on classes.oid = tables.partclass[keys.position]
where tables.partrelid >= 16384
