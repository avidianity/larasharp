WITH deleted AS (
    DELETE FROM framework.cache_entries WHERE scope = $1 AND key = $2 RETURNING value, expires
)
SELECT value FROM deleted WHERE expires > $3
