update framework.cache_entries set value = cast(cast(value as bigint) + cast(@value as bigint) as text)
where scope = @scope and key = @key and expires > floor(extract(epoch from clock_timestamp()) * 1000)::bigint returning value, expires - floor(extract(epoch from clock_timestamp()) * 1000)::bigint;
