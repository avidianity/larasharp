select held.id, held.client_id, held.user_id, held.scopes, held.resource, held.refreshable
from oauth_grants held
left join oauth_clients client on client.id = held.client_id
where held.id = @id and held.revoked_at is null and client.revoked_at is null;
