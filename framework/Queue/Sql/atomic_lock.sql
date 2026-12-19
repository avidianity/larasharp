-- $1 key, $2 owner, $3 expires at, $4 now
insert into framework.job_atomics as current (key, owner, value, expires_at)
values ($1, $2, 0, $3)
on conflict (key) do update
set owner = excluded.owner, value = 0, expires_at = excluded.expires_at
where current.expires_at <= $4
returning key;
