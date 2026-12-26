update only framework.oauth_grants as grants
set revoked_at = revoked.revoked_at
from unnest(cast(@ids as text []), cast(@times as timestamptz [])) as revoked (id, revoked_at)
where grants.id = revoked.id and grants.revoked_at is null
