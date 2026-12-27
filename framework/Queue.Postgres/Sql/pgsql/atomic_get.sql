select value from framework.job_atomics where key = @key and expires_at > @now;
