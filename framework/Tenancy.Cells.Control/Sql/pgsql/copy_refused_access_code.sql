-- A foreign key has triggers of PostgreSQL itself. They run only for a new row or for a change of the columns of the key.
select format('has the trigger %I', triggers.tgname)
from pg_trigger as triggers
left join pg_constraint as keys on keys.oid = triggers.tgconstraint and keys.contype = 'f' and keys.confrelid = to_regclass('framework.oauth_grants')
where triggers.tgrelid = cast(@table as regclass) and not (@has_foreign_keys and triggers.tgisinternal and keys.oid is not null)
union all
select format('has the rule %I', rules.rulename)
from pg_rewrite as rules
where rules.ev_class = cast(@table as regclass)
