-- codeint-ignore-file function-on-filter-column -- One table has few indexes.
-- PostgreSQL runs the expression of a check and of an index for each row that somebody writes.
select format('has the constraint %I', constraints.conname)
from pg_constraint as constraints
where constraints.conrelid = cast(@table as regclass) and constraints.contype not in ('p', 'u', 'n')
    and not (@has_foreign_keys and constraints.contype = 'f' and constraints.confrelid = to_regclass('framework.oauth_grants'))
union all
select format('has the index %s with an expression', indexes.indexrelid::regclass)
from pg_index as indexes
where indexes.indrelid = cast(@table as regclass) and coalesce(indexes.indexprs, indexes.indpred) is not null
