INSERT INTO framework.cache_entries AS old (scope, key, value, expires)
VALUES (@scope, @key, @value, @until)
ON CONFLICT (scope, key) DO UPDATE SET
    value = excluded.value,
    expires = excluded.expires
WHERE old.expires <= @now
RETURNING value
