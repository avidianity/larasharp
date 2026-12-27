SELECT CASE WHEN expires > @now THEN value END FROM framework.cache_entries WHERE scope = @scope AND key = @key
