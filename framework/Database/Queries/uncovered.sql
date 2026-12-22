select c.relname::text from pg_class c
left join pg_trigger t on t.tgrelid = c.oid
    and t.tgfoid = 'history.capture()'::regprocedure
    and t.tgtype = 29 and t.tgenabled in ('O','A') and t.tgqual is null
where c.relnamespace = 'public'::regnamespace and c.relkind in ('r','p')
and c.relname not in ('migrations','security_audit') and t.oid is null;
