UPDATE framework.cache_entries
SET value = (value::bigint - 1)::text
WHERE scope = $1 AND key = $2 AND expires > $3
