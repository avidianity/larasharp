update cache_entries set value = @value, expires = cast(unixepoch('subsec') * 1000 as integer) + @ttl
where scope = @scope and key = @key and expires > cast(unixepoch('subsec') * 1000 as integer) and value = @expected returning value, expires - cast(unixepoch('subsec') * 1000 as integer);
