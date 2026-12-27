insert into framework.job_atomics (key, owner, value, expires_at)
values (@key, null, @value, clock_timestamp() + @ttl * interval '1 millisecond')
on conflict (key) do update set value = excluded.value, expires_at = clock_timestamp() + @ttl * interval '1 millisecond', owner = null;
