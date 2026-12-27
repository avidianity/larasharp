insert into framework.job_atomics as current (key, owner, value, expires_at)
values (@key, @owner, 0, @until)
on conflict (key) do update
set owner = excluded.owner, value = 0, expires_at = excluded.expires_at
where current.expires_at <= @now
returning key;
