-- Return a reserved job to the delayed set and take back the attempt that the reservation counted.
-- KEYS[1] delayed set, KEYS[2] reserved set; ARGV[1] reserved payload, ARGV[2] availability in milliseconds.
local count, start = string.match(ARGV[1], '^(%d+):()')
if count and redis.call('zrem', KEYS[2], ARGV[1]) == 1 then
    local job = (tonumber(count) - 1) .. ':' .. string.sub(ARGV[1], start)
    redis.call('zadd', KEYS[1], ARGV[2], job)
    return 1
end
return 0
