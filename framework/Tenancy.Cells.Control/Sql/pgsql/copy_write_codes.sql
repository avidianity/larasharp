update only framework.oauth_codes as codes
set used_at = used.used_at
from unnest(cast(@ids as text []), cast(@times as timestamptz [])) as used (hash, used_at)
where codes.hash = used.hash and codes.used_at is null
