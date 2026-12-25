insert into framework.revoked_tokens as revoked (token_id, expires_at)
values (@token_id, @expires_at)
on conflict (token_id) do update set expires_at = greatest(revoked.expires_at, excluded.expires_at)
