-- Reserve the next ready job and count the attempt.
-- KEYS[1] ready list, KEYS[2] reserved set; ARGV[1] reservation expiry in milliseconds.
-- Prefix the opaque payload with reservations since enqueue. Unprefixed jobs include old releases and expired reservations.
local job = redis.call('lpop', KEYS[1])
if not job then
    return false
end
local count, start = string.match(job, '^(%d+):()')
local reserved = ((tonumber(count) or 0) + 1) .. ':' .. string.sub(job, start or 1)
redis.call('zadd', KEYS[2], ARGV[1], reserved)
return reserved
