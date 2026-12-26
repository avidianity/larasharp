-- The conditions of the triggers. PostgreSQL prints one only inside the whole trigger, so this pattern skips each quoted name and text.
-- The object, the name of the fact, the statement around the text of the fact, and the query that prints it again.
select
    format('pg_class %s', triggers.tgrelid),
    format('condition of trigger %I on %s', triggers.tgname, triggers.tgrelid::regclass),
    'create view pg_temp.larasharp_print as select ',
    coalesce(
        substring(
            pg_get_triggerdef(triggers.oid)
            from '^(?:[^"'']|"[^"]*")*? WHEN \(((?:[^"'']|"[^"]*"|''[^'']*'')*?)\) EXECUTE FUNCTION .*$'
        ),
        pg_get_triggerdef(triggers.oid)
    ),
    format(' as value from only %1$s as old cross join only %1$s as new', triggers.tgrelid::regclass),
    'select pg_get_viewdef(''pg_temp.larasharp_print''::regclass)'
from pg_trigger as triggers
where triggers.tgqual is not null and not triggers.tgisinternal
