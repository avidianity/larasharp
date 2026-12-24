update framework.oauth_grants
set revoked_at = @now
where client_id = @client_id and revoked_at is null
    and id in (select grant_id from framework.oauth_refresh_tokens where hash = @hash and used_at is not null);
