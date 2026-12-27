insert into framework.job_atomics (key, owner, value, expires_at)
values (@key, null, @value, @until)
on conflict (key) do update set value = excluded.value, expires_at = excluded.expires_at, owner = null;
