-- codeint-ignore-next-line select-without-filter-or-limit -- An administrator needs every client to find the one to revoke.
select id, name, secret_hash, redirect_uris, grant_types, scopes, first_party, is_dynamic, created_at, revoked_at
from framework.oauth_clients
order by created_at, id;
