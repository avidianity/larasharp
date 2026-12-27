INSERT INTO framework.cache_entries AS old (scope, key, value, expires)
VALUES (@scope, @key, @value, @until)
ON CONFLICT (scope, key) DO UPDATE SET
    value = CASE WHEN @verb = 'increment' AND old.expires > @now
        THEN (old.value::bigint + @value::bigint)::text ELSE excluded.value END,
    expires = CASE WHEN @verb = 'increment' AND old.expires > @now
        THEN old.expires ELSE excluded.expires END
WHERE @verb <> 'add' OR old.expires <= @now
RETURNING value
