insert into framework.job_atomics as current (key, owner, value, expires_at)
values (@key, @owner, 0, clock_timestamp() + @ttl * interval '1 millisecond')
on conflict (key) do update
set owner = excluded.owner, value = 0, expires_at = clock_timestamp() + @ttl * interval '1 millisecond'
where current.expires_at <= clock_timestamp()
returning key;
