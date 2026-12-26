select grants.id, grants.revoked_at from only framework.oauth_grants as grants where grants.revoked_at is not null
