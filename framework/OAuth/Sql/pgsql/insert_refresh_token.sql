insert into framework.oauth_refresh_tokens (hash, grant_id, expires_at)
values (@hash, @grant_id, @expires_at);
