insert into framework.oauth_codes (hash, grant_id, redirect_uri, challenge, expires_at)
values (@hash, @grant_id, @redirect_uri, @challenge, @expires_at);
