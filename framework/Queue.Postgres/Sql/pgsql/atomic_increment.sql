-- @until is the end of the window, which counts only for a new one.
insert into framework.job_atomics as current (key, owner, value, expires_at)
values (@key, null, 1, @until)
on conflict (key) do update
set value = case when current.expires_at <= @now then 1 else current.value + 1 end,
    expires_at = case when current.expires_at <= @now then excluded.expires_at else current.expires_at end
returning value, expires_at;
