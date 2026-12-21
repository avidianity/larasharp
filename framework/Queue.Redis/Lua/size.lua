-- Read all three states atomically so a reservation cannot count a job twice.
local ready = redis.call('llen', KEYS[1])
local delayed = redis.call('zcard', KEYS[2])
local reserved = redis.call('zcard', KEYS[3])
return ready + delayed + reserved
