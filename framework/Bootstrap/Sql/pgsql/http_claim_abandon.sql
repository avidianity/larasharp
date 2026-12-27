UPDATE framework.cache_entries
SET expires = @until
WHERE scope = @scope AND key = @key AND expires > @now AND value = @expected
