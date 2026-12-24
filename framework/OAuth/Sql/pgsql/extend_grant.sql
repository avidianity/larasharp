update framework.oauth_grants
set expires_at = @expires_at
where id = @id;
