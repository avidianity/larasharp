DELETE FROM framework.cache_entries WHERE scope = @scope AND key = @key AND expires > @now AND value = @value RETURNING value
