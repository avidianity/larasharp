-- The default values, and the expressions of generated columns.
-- The object, the name of the fact, the statement around the text of the fact, and the query that prints it again.
select
    format('pg_class %s', defaults.adrelid),
    format('default of column %s.%I', defaults.adrelid::regclass, columns.attname),
    'create view pg_temp.larasharp_print as select ',
    pg_get_expr(defaults.adbin, defaults.adrelid),
    format(' as value from only %s', defaults.adrelid::regclass),
    'select pg_get_viewdef(''pg_temp.larasharp_print''::regclass)'
from pg_attrdef as defaults
inner join pg_attribute as columns on columns.attrelid = defaults.adrelid and columns.attnum = defaults.adnum
where defaults.oid >= 16384
