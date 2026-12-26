-- codeint-ignore-file table-read-twice -- Each part of the list needs another row of the catalog.
-- What makes the table of revoked tokens run code of the tenant when the control login reads it or writes to it.
select 'is not a normal table'
from pg_class as tables
where tables.oid = to_regclass('framework.revoked_tokens') and tables.relkind <> 'r'
union all
select 'has row level security'
from pg_class as tables
where tables.oid = to_regclass('framework.revoked_tokens') and tables.relrowsecurity
union all
select format('has the trigger %I', triggers.tgname)
from pg_trigger as triggers
where triggers.tgrelid = to_regclass('framework.revoked_tokens')
union all
select format('has the rule %I', rules.rulename)
from pg_rewrite as rules
where rules.ev_class = to_regclass('framework.revoked_tokens')
