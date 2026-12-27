insert into job_atomics as current (key, owner, value, expires_at)
values (@key, null, 1, cast(unixepoch('subsec') * 1000 as integer) + @ttl)
on conflict (key) do update
set value = case when current.expires_at <= cast(unixepoch('subsec') * 1000 as integer) then 1 else current.value + 1 end,
    expires_at = case when current.expires_at <= cast(unixepoch('subsec') * 1000 as integer) then cast(unixepoch('subsec') * 1000 as integer) + @ttl else current.expires_at end
returning value, expires_at - cast(unixepoch('subsec') * 1000 as integer);
