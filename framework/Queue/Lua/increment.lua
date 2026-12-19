-- Increment a counter and start its window on the first hit. ARGV[1] window in milliseconds.
local value = redis.call('incr', KEYS[1])
if value == 1 then
    redis.call('pexpire', KEYS[1], ARGV[1])
end
return {value, redis.call('pttl', KEYS[1])}
