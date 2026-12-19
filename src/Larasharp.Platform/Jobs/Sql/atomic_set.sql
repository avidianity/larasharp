-- $1 key, $2 value, $3 expires at
insert into framework.job_atomics (key, owner, value, expires_at)
values ($1, null, $2, $3)
on conflict (key) do update set value = excluded.value, expires_at = excluded.expires_at, owner = null;
