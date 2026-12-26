-- codeint-ignore-file select-without-filter-or-limit -- The rows come from a parameter.
insert into framework.revoked_tokens as tokens (token_id, expires_at)
select added.token_id, added.expires_at
from unnest(cast(@ids as text []), cast(@expiries as timestamptz [])) as added (token_id, expires_at)
on conflict (token_id) do update set expires_at = greatest(tokens.expires_at, excluded.expires_at)
