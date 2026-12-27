insert into framework.job_atomics as current (key, owner, value, expires_at)
values (@key, null, 1, clock_timestamp() + @ttl * interval '1 millisecond')
on conflict (key) do update
set value = case when current.expires_at <= clock_timestamp() then 1 else current.value + 1 end,
    expires_at = case when current.expires_at <= clock_timestamp() then clock_timestamp() + @ttl * interval '1 millisecond' else current.expires_at end
returning value, ceil(extract(epoch from expires_at - clock_timestamp()) * 1000)::bigint;
