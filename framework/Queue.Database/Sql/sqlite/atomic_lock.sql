insert into job_atomics (key, owner, value, expires_at)
values (@key, @owner, 0, cast(unixepoch('subsec') * 1000 as integer) + @ttl)
on conflict (key) do update
set owner = excluded.owner, value = 0, expires_at = cast(unixepoch('subsec') * 1000 as integer) + @ttl
where job_atomics.expires_at <= cast(unixepoch('subsec') * 1000 as integer)
returning key;
