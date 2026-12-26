update only framework.oauth_refresh_tokens as tokens
set used_at = used.used_at
from unnest(cast(@ids as text []), cast(@times as timestamptz [])) as used (hash, used_at)
where tokens.hash = used.hash and tokens.used_at is null
