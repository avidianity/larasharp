select clients.id, clients.revoked_at from only framework.oauth_clients as clients where clients.revoked_at is not null
