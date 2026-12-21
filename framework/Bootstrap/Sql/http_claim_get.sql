SELECT value FROM framework.cache_entries
WHERE scope = $1 AND key = $2 AND expires > $3
