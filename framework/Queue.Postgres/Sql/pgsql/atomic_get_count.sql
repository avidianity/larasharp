select value, expires_at from framework.job_atomics where key = @key and expires_at > @now;
