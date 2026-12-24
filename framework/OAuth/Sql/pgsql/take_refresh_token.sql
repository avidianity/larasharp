update framework.oauth_refresh_tokens
set used_at = @now
where hash = @hash and used_at is null
    and grant_id in (select id from framework.oauth_grants where client_id = @client_id)
returning grant_id, expires_at, used_at is not null as is_used;
