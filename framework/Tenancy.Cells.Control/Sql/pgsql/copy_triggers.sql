-- codeint-ignore-file table-read-twice -- Each part of the list reads other rows of the catalog.
-- The list of the expressions has the condition, so the pattern takes it out. It skips each quoted name and text.
select
    format('pg_class %s', triggers.tgrelid),
    'trigger',
    format('%I on %s', triggers.tgname, triggers.tgrelid::regclass),
    concat_ws(
        ' ', triggers.tgenabled,
        regexp_replace(
            pg_get_triggerdef(triggers.oid),
            '^((?:[^"'']|"[^"]*")*?) WHEN \((?:[^"'']|"[^"]*"|''[^'']*'')*?\)( EXECUTE FUNCTION .*)$', '\1\2'
        )
    )
from pg_trigger as triggers
where not triggers.tgisinternal
union all
select format('pg_class %s', triggers.tgrelid), 'switched off checks', triggers.tgrelid::regclass::text, count(*)::text
from pg_trigger as triggers
where triggers.tgisinternal and triggers.tgenabled <> 'O'
group by triggers.tgrelid
union all
select format('pg_class %s', rules.ev_class), 'state of rule', format('%I on %s', rules.rulename, rules.ev_class::regclass), rules.ev_enabled::text
from pg_rewrite as rules
where rules.oid >= 16384 and rules.rulename <> '_RETURN'
