-- codeint-ignore-file table-read-twice -- The second read finds the options of the hidden table for large values.
select
    format('pg_class %s', classes.oid),
    pg_get_userbyid(classes.relowner)::text,
    jsonb_build_object(
        'persistence', classes.relpersistence,
        'row security', classes.relrowsecurity,
        'forced row security', classes.relforcerowsecurity,
        'replica identity', classes.relreplident,
        'options', classes.reloptions,
        'toast options', toasts.reloptions,
        'populated', classes.relispopulated,
        'method', methods.amname,
        'tablespace', spaces.spcname,
        'of type', nullif(classes.reloftype, 0)::regtype::text,
        'partition bound', pg_get_expr(classes.relpartbound, classes.oid)
    )::text
from pg_class as classes
left join pg_class as toasts on toasts.oid = classes.reltoastrelid
left join pg_am as methods on methods.oid = classes.relam
left join pg_tablespace as spaces on spaces.oid = classes.reltablespace
where classes.oid >= 16384 and classes.relnamespace <> 'pg_toast'::regnamespace
