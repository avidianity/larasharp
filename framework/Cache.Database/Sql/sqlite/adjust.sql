update cache_entries set value = case
    when cast(cast(value as integer) as text) <> value then null
    when typeof(cast(value as integer) + cast(@value as integer)) = 'integer' then cast(cast(value as integer) + cast(@value as integer) as text)
    else abs(-9223372036854775808)
end
where scope = @scope and key = @key and expires > cast(unixepoch('subsec') * 1000 as integer) returning value, expires - cast(unixepoch('subsec') * 1000 as integer);
