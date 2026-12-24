update framework.oauth_grants
set revoked_at = @now
where id = @id and revoked_at is null;
