-- codeint-ignore-file select-without-filter-or-limit -- The rows come from a parameter.
-- A client that is the address of a document has no row until somebody revokes it. So a missing row must be added, in the form that the OAuth package gives it.
insert into framework.oauth_clients as clients (id, name, redirect_uris, grant_types, first_party, is_dynamic, created_at, last_used_at, revoked_at)
select revoked.id, revoked.id, '', '', false, false, revoked.revoked_at, revoked.revoked_at, revoked.revoked_at
from unnest(cast(@ids as text []), cast(@times as timestamptz [])) as revoked (id, revoked_at)
on conflict (id) do update set revoked_at = coalesce(clients.revoked_at, excluded.revoked_at)
