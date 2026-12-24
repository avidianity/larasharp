insert into framework.oauth_clients (id, name, redirect_uris, grant_types, first_party, is_dynamic, created_at, last_used_at, revoked_at)
values (@id, @id, '', '', false, false, @now, @now, @now)
on conflict (id) do update set revoked_at = excluded.revoked_at;
