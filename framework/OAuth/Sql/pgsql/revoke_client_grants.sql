update framework.oauth_grants
set revoked_at = @now
where client_id = @client_id and revoked_at is null;
