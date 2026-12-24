insert into framework.oauth_grants (id, client_id, user_id, scopes, resource, refreshable, created_at, expires_at)
values (@id, @client_id, @user_id, @scopes, @resource, @refreshable, @created_at, @expires_at);
