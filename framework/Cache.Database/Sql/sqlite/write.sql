insert into cache_entries as old (scope, key, value, expires)
values (@scope, @key, @value, cast(unixepoch('subsec') * 1000 as integer) + @ttl)
on conflict (scope, key) do update set
    value = case when @verb = 'Increment' and old.expires > cast(unixepoch('subsec') * 1000 as integer)
        then case
            when cast(cast(old.value as integer) as text) <> old.value then null
            when typeof(cast(old.value as integer) + cast(@value as integer)) = 'integer' then cast(cast(old.value as integer) + cast(@value as integer) as text)
            else abs(-9223372036854775808)
        end else excluded.value end,
    expires = case when @verb = 'Increment' and old.expires > cast(unixepoch('subsec') * 1000 as integer)
        then old.expires else cast(unixepoch('subsec') * 1000 as integer) + @ttl end
where @verb <> 'Add' or old.expires <= cast(unixepoch('subsec') * 1000 as integer)
returning value, expires - cast(unixepoch('subsec') * 1000 as integer);
