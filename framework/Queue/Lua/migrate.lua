-- Move due delayed jobs and expired reservations back onto the ready list.
-- KEYS[1] ready list, KEYS[2] delayed set, KEYS[3] reserved set; ARGV[1] current time in milliseconds.
for index = 2, 3 do
    local due = redis.call('zrangebyscore', KEYS[index], '-inf', ARGV[1])
    if #due > 0 then
        redis.call('zremrangebyscore', KEYS[index], '-inf', ARGV[1])
        for start = 1, #due, 100 do
            redis.call('rpush', KEYS[1], unpack(due, start, math.min(start + 99, #due)))
        end
    end
end
return true
