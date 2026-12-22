-- $1 key, $2 now
select value, expires_at from framework.job_atomics where key = $1 and expires_at > $2;
