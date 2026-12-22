-- Read a counter and its remaining TTL in milliseconds without modifying it.
-- KEYS[1] counter key.
local value = redis.call('get', KEYS[1])
if not value then
    return nil
end
local ttl = redis.call('pttl', KEYS[1])
return {tonumber(value), ttl}
