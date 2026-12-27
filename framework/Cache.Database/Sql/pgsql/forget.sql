delete from framework.cache_entries where scope = @scope and key = @key returning value, expires - floor(extract(epoch from clock_timestamp()) * 1000)::bigint;
