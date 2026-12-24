-- Return a reserved job to the delayed set and take back the attempt that the reservation counted.
-- KEYS[1] delayed set, KEYS[2] reserved set; ARGV[1] reserved payload, ARGV[2] availability in milliseconds.
-- The payload serializer writes "attempts" first, so the first match is the top-level counter.
if redis.call('zrem', KEYS[2], ARGV[1]) == 1 then
    local job = string.gsub(ARGV[1], '"attempts":(%d+)', function(count)
        return '"attempts":' .. (tonumber(count) - 1)
    end, 1)
    redis.call('zadd', KEYS[1], ARGV[2], job)
    return 1
end
return 0
