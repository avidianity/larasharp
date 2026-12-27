update framework.cache_entries set value = @value, expires = floor(extract(epoch from clock_timestamp()) * 1000)::bigint + @ttl
where scope = @scope and key = @key and expires > floor(extract(epoch from clock_timestamp()) * 1000)::bigint and value = @expected returning value, expires - floor(extract(epoch from clock_timestamp()) * 1000)::bigint;
