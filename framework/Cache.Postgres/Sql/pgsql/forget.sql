WITH deleted AS (
    DELETE FROM framework.cache_entries WHERE scope = @scope AND key = @key RETURNING value, expires
)
SELECT value FROM deleted WHERE expires > @now
