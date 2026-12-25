select token_id
from framework.revoked_tokens
where token_id = @token_id and expires_at > @now
