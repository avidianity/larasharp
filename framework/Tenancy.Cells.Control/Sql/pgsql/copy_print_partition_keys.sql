-- The expressions of partition keys. A view cannot have a column that is a row, so it asks if the row is null.
-- The object, the name of the fact, the statement around the text of the fact, and the query that prints it again.
select
    format('pg_class %s', tables.partrelid),
    'expressions of the partition key of ' || tables.partrelid::regclass,
    'create view pg_temp.larasharp_print as select row(',
    pg_get_expr(tables.partexprs, tables.partrelid),
    format(') is null as value from only %s', tables.partrelid::regclass),
    'select pg_get_viewdef(''pg_temp.larasharp_print''::regclass)'
from pg_partitioned_table as tables
where tables.partexprs is not null
