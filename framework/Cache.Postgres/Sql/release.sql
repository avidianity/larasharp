DELETE FROM framework.cache_entries WHERE scope = $1 AND key = $2 AND expires > $3 AND value = $4 RETURNING value
