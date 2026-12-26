-- The check constraints of tables and domains. The word VALUE of a domain reads the column of the same name.
-- The object, the name of the fact, the statement around the text of the fact, and the query that prints it again.
select
    coalesce('pg_class ' || nullif(constraints.conrelid, 0), 'pg_type ' || constraints.contypid),
    format(
        'condition of constraint %s on %s', constraints.conname,
        coalesce(nullif(constraints.conrelid, 0)::regclass::text, constraints.contypid::regtype::text)
    ),
    'create view pg_temp.larasharp_print as select ',
    pg_get_expr(constraints.conbin, constraints.conrelid),
    coalesce(
        ' as value from only ' || nullif(constraints.conrelid, 0)::regclass,
        format(' as value from (select cast(null as %s) as value) as source', format_type(types.typbasetype, types.typtypmod))
    ),
    'select pg_get_viewdef(''pg_temp.larasharp_print''::regclass)'
from pg_constraint as constraints
left join pg_type as types on types.oid = constraints.contypid
where constraints.oid >= 16384 and constraints.contype = 'c'
