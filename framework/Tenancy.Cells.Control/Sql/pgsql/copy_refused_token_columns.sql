-- codeint-ignore-file function-on-filter-column -- One table has few columns.
-- What makes the columns of the table of revoked tokens run code of the tenant when the control login writes to it.
select format('has the constraint %I', constraints.conname)
from pg_constraint as constraints
where constraints.conrelid = to_regclass('framework.revoked_tokens') and constraints.contype not in ('p', 'u', 'n')
union all
select format('has the index %s with an expression', indexes.indexrelid::regclass)
from pg_index as indexes
where indexes.indrelid = to_regclass('framework.revoked_tokens') and coalesce(indexes.indexprs, indexes.indpred) is not null
union all
select format('has the column %I with a default or with another type', columns.attname)
from pg_attribute as columns
where columns.attrelid = to_regclass('framework.revoked_tokens') and columns.attnum > 0 and not columns.attisdropped
    and (columns.atthasdef or columns.atttypid not in ('text'::regtype, 'timestamptz'::regtype))
