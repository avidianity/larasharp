select id, name, secret_hash, redirect_uris, grant_types, scopes, first_party, is_dynamic, created_at, revoked_at
from framework.oauth_clients
where id = @id;
