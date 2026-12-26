-- codeint-ignore-file function-on-filter-column -- The catalog has few rows, and the function gives the answer that PostgreSQL itself uses.
-- codeint-ignore-file table-read-twice -- Each part of the list reads other rows of the catalog.
select format('the control login may not read %s, because its owner lost that right; run: grant select on %s to %I;', tables.oid::regclass, tables.oid::regclass, @login)
from pg_class as tables
where tables.oid >= 16384 and tables.relnamespace::regnamespace::text !~ '^pg_' and tables.relkind in ('r', 'p', 'm', 'v', 'S') and not has_table_privilege(tables.oid, 'select')
union all
select format('%s hides rows also from its owner, so the control login needs BYPASSRLS to compare them', tables.oid::regclass)
from pg_class as tables
where tables.relnamespace::regnamespace::text !~ '^pg_' and tables.relrowsecurity and tables.relforcerowsecurity and not cast(@sees_all as boolean)
