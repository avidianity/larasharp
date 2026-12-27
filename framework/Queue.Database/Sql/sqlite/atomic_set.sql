insert into job_atomics (key, owner, value, expires_at)
values (@key, null, @value, cast(unixepoch('subsec') * 1000 as integer) + @ttl)
on conflict (key) do update set value = excluded.value, expires_at = cast(unixepoch('subsec') * 1000 as integer) + @ttl, owner = null;
