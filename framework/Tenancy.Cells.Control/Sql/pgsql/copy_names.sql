-- codeint-ignore-file select-without-filter-or-limit -- The rows come from a parameter.
-- codeint-ignore-file tables-without-join-condition -- The function runs once for each row and gives one row or a few.
select objects.type, objects.identity
from unnest(cast(@ids as text [])) with ordinality as named (id, position)
cross join pg_identify_object(split_part(named.id, ' ', 1)::regclass, split_part(named.id, ' ', 2)::oid, 0) as objects
order by named.position
