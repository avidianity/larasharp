INSERT INTO framework.cache_entries AS old (scope, key, value, expires)
VALUES ($1, $2, $4, $5)
ON CONFLICT (scope, key) DO UPDATE SET
    value = excluded.value,
    expires = excluded.expires
WHERE old.expires <= $3
RETURNING value
