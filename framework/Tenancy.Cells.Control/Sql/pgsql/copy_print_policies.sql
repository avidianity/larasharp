-- Both expressions of the policies.
-- The object, the name of the fact, the statement around the text of the fact, and the query that prints it again.
select
    format('pg_class %s', policies.polrelid),
    format('%s of policy %I on %s', parts.name, policies.polname, policies.polrelid::regclass),
    'create view pg_temp.larasharp_print as select ',
    parts.definition,
    format(' as value from only %s', policies.polrelid::regclass),
    'select pg_get_viewdef(''pg_temp.larasharp_print''::regclass)'
from pg_policy as policies
cross join lateral (
    values ('condition', pg_get_expr(policies.polqual, policies.polrelid)), ('check', pg_get_expr(policies.polwithcheck, policies.polrelid))
) as parts (name, definition)
where parts.definition is not null
