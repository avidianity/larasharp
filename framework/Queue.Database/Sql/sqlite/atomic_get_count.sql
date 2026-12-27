select value, expires_at - cast(unixepoch('subsec') * 1000 as integer) from job_atomics where key = @key and expires_at > cast(unixepoch('subsec') * 1000 as integer);
