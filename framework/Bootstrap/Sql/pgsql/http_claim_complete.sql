UPDATE framework.cache_entries
SET value = @value, expires = @until
WHERE scope = @scope AND key = @key AND expires > @now AND value = @expected
