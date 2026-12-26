select trigger.tgrelid::bigint
from pg_trigger trigger
where trigger.tgfoid = to_regprocedure('history.capture()')
    and trigger.tgtype = 29
    and trigger.tgenabled in ('O', 'A')
    and trigger.tgqual is null
