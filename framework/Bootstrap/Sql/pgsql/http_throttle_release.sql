UPDATE framework.cache_entries
SET value = (value::bigint - 1)::text
WHERE scope = @scope AND key = @key AND expires > @now
