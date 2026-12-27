delete from cache_entries where scope = @scope and key = @key returning value, expires - cast(unixepoch('subsec') * 1000 as integer);
