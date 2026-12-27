insert into framework.cache_entries as old (scope, key, value, expires)
values (@scope, @key, @value, floor(extract(epoch from clock_timestamp()) * 1000)::bigint + @ttl)
on conflict (scope, key) do update set
    value = case when @verb = 'Increment' and old.expires > floor(extract(epoch from clock_timestamp()) * 1000)::bigint
        then cast(cast(old.value as bigint) + cast(@value as bigint) as text) else excluded.value end,
    expires = case when @verb = 'Increment' and old.expires > floor(extract(epoch from clock_timestamp()) * 1000)::bigint
        then old.expires else floor(extract(epoch from clock_timestamp()) * 1000)::bigint + @ttl end
where @verb <> 'Add' or old.expires <= floor(extract(epoch from clock_timestamp()) * 1000)::bigint
returning value, expires - floor(extract(epoch from clock_timestamp()) * 1000)::bigint;
