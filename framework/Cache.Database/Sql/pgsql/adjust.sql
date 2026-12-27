with locked as materialized (
    select 1 from framework.cache_entries where scope = @scope and key = @key for update
), stamp as materialized (
    select floor(extract(epoch from clock_timestamp()) * 1000)::bigint as ms from locked limit 1
)
-- codeint-ignore-next-line table-read-twice -- Lock the row before sampling the clock for the update.
update framework.cache_entries set value = case
    when value !~ '^(0|-?[1-9][0-9]{0,18})$' then null
    when cast(value as numeric) not between -9223372036854775808 and 9223372036854775807 then null
    else cast(cast(value as bigint) + cast(@value as bigint) as text)
end
from stamp
where scope = @scope and key = @key and expires > stamp.ms
returning value, expires - stamp.ms;
