UPDATE framework.cache_entries
SET value = $5, expires = $6
WHERE scope = $1 AND key = $2 AND expires > $3 AND value = $4
