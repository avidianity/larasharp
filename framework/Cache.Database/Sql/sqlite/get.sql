select value, expires - cast(unixepoch('subsec') * 1000 as integer) from cache_entries where scope = @scope and key = @key and expires > cast(unixepoch('subsec') * 1000 as integer);
