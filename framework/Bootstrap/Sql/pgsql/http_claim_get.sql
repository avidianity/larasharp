SELECT value FROM framework.cache_entries
WHERE scope = @scope AND key = @key AND expires > @now
