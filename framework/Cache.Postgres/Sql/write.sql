INSERT INTO framework.cache_entries AS old (scope, key, value, expires)
VALUES ($1, $2, $4, $5)
ON CONFLICT (scope, key) DO UPDATE SET
    value = CASE WHEN $6 = 'increment' AND old.expires > $3
        THEN (old.value::bigint + $4::bigint)::text ELSE excluded.value END,
    expires = CASE WHEN $6 = 'increment' AND old.expires > $3
        THEN old.expires ELSE excluded.expires END
WHERE $6 <> 'add' OR old.expires <= $3
RETURNING value
