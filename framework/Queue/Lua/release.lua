-- Return a reserved job to the delayed set when this worker still owns the reservation.
-- KEYS[1] delayed set, KEYS[2] reserved set; ARGV[1] reserved payload, ARGV[2] availability in milliseconds.
if redis.call('zrem', KEYS[2], ARGV[1]) == 1 then
    redis.call('zadd', KEYS[1], ARGV[2], ARGV[1])
    return 1
end
return 0
