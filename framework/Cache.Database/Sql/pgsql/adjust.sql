update framework.cache_entries set value = case
    when value !~ '^(0|-?[1-9][0-9]{0,18})$' then null
    when cast(value as numeric) not between -9223372036854775808 and 9223372036854775807 then null
    else cast(cast(value as bigint) + cast(@value as bigint) as text)
end
where scope = @scope and key = @key and expires > floor(extract(epoch from clock_timestamp()) * 1000)::bigint returning value, expires - floor(extract(epoch from clock_timestamp()) * 1000)::bigint;
