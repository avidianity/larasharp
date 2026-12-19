-- Reserve the next ready job and count the attempt.
-- KEYS[1] ready list, KEYS[2] reserved set; ARGV[1] reservation expiry in milliseconds.
-- The payload serializer writes "attempts" first, so the first match is the top-level counter.
local job = redis.call('lpop', KEYS[1])
if not job then
    return false
end
local reserved = string.gsub(job, '"attempts":(%d+)', function(count)
    return '"attempts":' .. (tonumber(count) + 1)
end, 1)
redis.call('zadd', KEYS[2], ARGV[1], reserved)
return reserved
