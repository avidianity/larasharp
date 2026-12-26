-- codeint-ignore-file table-read-twice -- Each part of the list reads other rows of the catalog.
-- Statements that print a count and two sums over the hash of every row. A row counts with its text, so its place does not matter.
select
    format('pg_class %s', classes.oid),
    'the rows of ' || classes.oid::regclass::text,
    format(
        'select count(*)::text, sum((''x'' || left(hashed.hash, 16))::bit(64)::bigint)::text, sum((''x'' || substr(hashed.hash, 17, 16))::bit(64)::bigint)::text '
        || 'from (select encode(sha256(convert_to(row(entries.*)::text, getdatabaseencoding())), ''hex'') as hash from only %s as entries) as hashed',
        classes.oid::regclass
    )
from pg_class as classes
where classes.relkind in ('r', 'm') and classes.relispopulated and classes.oid >= 16384 and classes.relnamespace <> 'pg_toast'::regnamespace
union all
select
    format('pg_class %s', classes.oid),
    'the value of the sequence ' || classes.oid::regclass::text,
    format('select last_value::text, is_called::text, '''' from %s', classes.oid::regclass)
from pg_class as classes
where classes.relkind = 'S' and classes.oid >= 16384
