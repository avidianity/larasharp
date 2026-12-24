select grant_id, expires_at, used_at is not null as is_used
from framework.oauth_refresh_tokens
where hash = @hash;
