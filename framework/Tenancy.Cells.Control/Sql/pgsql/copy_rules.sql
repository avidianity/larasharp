-- The rules. The print happens after all of them are dropped, which makes room for the same name.
-- The object, the name of the fact, the statement around the text of the fact, and the query that prints it again.
select
    format('pg_class %s', rules.ev_class),
    format('rule %I on %s', rules.rulename, rules.ev_class::regclass),
    '',
    pg_get_ruledef(rules.oid),
    '',
    format('select pg_get_ruledef(oid) from pg_rewrite where ev_class = %s and rulename = %L', rules.ev_class, rules.rulename)
from pg_rewrite as rules
where rules.oid >= 16384 and rules.rulename <> '_RETURN'
