update framework.oauth_grants
set revoked_at = @now
where user_id = @user_id and client_id = @client_id and revoked_at is null;
