-- Before version 18, a required column has no constraint of its own. The list of the columns compares it anyway.
-- The list of the expressions has the condition of a check, so only the words after it stand here.
-- An exclusion has the columns and expressions of its index, so only its operators stand here.
select
    coalesce('pg_class ' || nullif(constraints.conrelid, 0), 'pg_type ' || constraints.contypid),
    'constraint',
    concat_ws(' on ', constraints.conname, coalesce(nullif(constraints.conrelid, 0)::regclass::text, constraints.contypid::regtype::text)),
    concat_ws(
        ' ', constraints.contype,
        case
            when constraints.contype = 'x'
                then concat_ws(' ', constraints.conexclop::regoperator [], constraints.condeferrable, constraints.condeferred)
            when starts_with(definitions.text, definitions.condition)
                then substr(definitions.text, length(definitions.condition) + 1)
            else definitions.text
        end,
        constraints.convalidated, constraints.conislocal
    )
from pg_constraint as constraints
cross join lateral (
    values (pg_get_constraintdef(constraints.oid), format('CHECK (%s)', pg_get_expr(constraints.conbin, constraints.conrelid)))
) as definitions (text, condition)
where constraints.oid >= 16384 and constraints.contype <> 't' and (constraints.contype <> 'n' or cast(@has_required as boolean))
