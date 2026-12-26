-- codeint-ignore-file select-without-filter-or-limit -- The old database needs every revoked token.
select tokens.token_id, tokens.expires_at from only framework.revoked_tokens as tokens
