-- $1 key, $2 window end for a new window, $3 now
insert into framework.job_atomics as current (key, owner, value, expires_at)
values ($1, null, 1, $2)
on conflict (key) do update
set value = case when current.expires_at <= $3 then 1 else current.value + 1 end,
    expires_at = case when current.expires_at <= $3 then excluded.expires_at else current.expires_at end
returning value, expires_at;
