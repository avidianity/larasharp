-- codeint-ignore-file function-on-filter-column -- The catalogs have few rows.
-- Statements that prepare the second print of the expressions. A transaction that is rolled back runs them.
-- Without its constraints, a domain runs no function of the tenant when PostgreSQL reads a constant.
-- The objects of an extension belong to somebody else and stay.
select format('alter domain %s drop constraint %I', constraints.contypid::regtype, constraints.conname)
from pg_constraint as constraints
inner join pg_type as types on types.oid = constraints.contypid
where constraints.oid >= 16384 and constraints.contype = 'c' and pg_has_role(types.typowner, 'usage')
union all
select format('drop rule %I on %s', rules.rulename, rules.ev_class::regclass)
from pg_rewrite as rules
inner join pg_class as tables on tables.oid = rules.ev_class
where rules.oid >= 16384 and rules.rulename <> '_RETURN' and pg_has_role(tables.relowner, 'usage')
union all
select format('drop statistics %s.%I', statistics.stxnamespace::regnamespace, statistics.stxname)
from pg_statistic_ext as statistics
where statistics.oid >= 16384 and pg_has_role(statistics.stxowner, 'usage')
