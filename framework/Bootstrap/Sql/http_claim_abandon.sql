UPDATE framework.cache_entries
SET expires = $5
WHERE scope = $1 AND key = $2 AND expires > $3 AND value = $4
