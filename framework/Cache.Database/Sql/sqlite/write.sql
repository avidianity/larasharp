insert into cache_entries (scope, key, value, expires)
values (@scope, @key, @value, cast(unixepoch('subsec') * 1000 as integer) + @ttl)
on conflict (scope, key) do update set
    value = excluded.value, expires = excluded.expires
where @verb = 'Put' or cache_entries.expires <= excluded.expires - @ttl
returning value, expires - cast(unixepoch('subsec') * 1000 as integer);
