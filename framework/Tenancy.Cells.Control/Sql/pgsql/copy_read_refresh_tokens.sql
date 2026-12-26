select tokens.hash, tokens.used_at from only framework.oauth_refresh_tokens as tokens where tokens.used_at is not null
