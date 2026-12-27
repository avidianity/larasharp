INSERT INTO framework.cache_entries AS old (scope, key, value, expires)
VALUES (@scope, @key, '1', @until)
ON CONFLICT (scope, key) DO UPDATE SET
    value = CASE WHEN old.expires > @now THEN (old.value::bigint + 1)::text ELSE '1' END,
    expires = CASE WHEN old.expires > @now THEN old.expires ELSE excluded.expires END
RETURNING value::bigint, expires
