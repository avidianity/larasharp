-- Move due delayed jobs and expired reservations back onto the ready list in bounded batches.
-- KEYS[1] ready list, KEYS[2] delayed set, KEYS[3] reserved set; ARGV[1] current time in milliseconds.
for index = 2, 3 do
    local due = redis.call('zrangebyscore', KEYS[index], '-inf', ARGV[1], 'LIMIT', 0, 100)
    if #due > 0 then
        redis.call('zrem', KEYS[index], unpack(due))
        redis.call('rpush', KEYS[1], unpack(due))
    end
end
return true
