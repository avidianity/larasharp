insert into job_atomics (key, owner, value, expires_at)
values (@key, null, 1, cast(unixepoch('subsec') * 1000 as integer) + @ttl)
on conflict (key) do update
set value = case when job_atomics.expires_at <= cast(unixepoch('subsec') * 1000 as integer) then 1 else job_atomics.value + 1 end,
    expires_at = case when job_atomics.expires_at <= cast(unixepoch('subsec') * 1000 as integer) then cast(unixepoch('subsec') * 1000 as integer) + @ttl else job_atomics.expires_at end
returning value, expires_at - cast(unixepoch('subsec') * 1000 as integer);
