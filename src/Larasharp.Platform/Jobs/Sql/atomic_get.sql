-- $1 key, $2 now
select value from framework.job_atomics where key = $1 and expires_at > $2;
