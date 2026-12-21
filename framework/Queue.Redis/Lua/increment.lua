-- Increment a counter and ensure its window has an expiry. ARGV[1] window in milliseconds.
local value = redis.call('incr', KEYS[1])
local ttl = redis.call('pttl', KEYS[1])
if value == 1 or ttl < 0 then
    redis.call('pexpire', KEYS[1], ARGV[1])
    ttl = tonumber(ARGV[1])
end
return {value, ttl}
